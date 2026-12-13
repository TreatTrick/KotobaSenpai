using KotobaSenpai.Core.PhraseAnalysis;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class ParticleGlossaryServiceTests
{
    [Fact]
    public void Built_in_languages_resolve_without_touching_the_store_or_generator()
    {
        var store = new FakeStore();
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(store, generator);

        Assert.True(service.TryGetEntries("Simplified Chinese", out var chinese));
        Assert.True(service.TryGetEntries("English", out var english));

        Assert.Equal(BasicParticleCatalog.EntryCount, chinese.Count);
        Assert.Equal(BasicParticleCatalog.EntryCount, english.Count);
        Assert.Equal(0, store.LoadCount);
        Assert.Equal(0, generator.CallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_blank_language_never_triggers_a_warmup(string? language)
    {
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(new FakeStore(), generator);

        Assert.False(service.TryGetEntries(language, out var entries));
        Assert.Empty(entries);
        Assert.Equal(0, generator.CallCount);
    }

    [Fact]
    public void A_persisted_glossary_is_loaded_once_and_then_served_from_memory()
    {
        var store = new FakeStore();
        store.Save("French", CompleteGlossary("sens"));
        using var service = new ParticleGlossaryService(store, new FakeGenerator());

        Assert.True(service.TryGetEntries("French", out var first));
        Assert.True(service.TryGetEntries("French", out var second));

        Assert.Equal(BasicParticleCatalog.EntryCount, first.Count);
        Assert.Same(first, second);
        Assert.Equal(1, store.LoadCount);
    }

    [Fact]
    public void An_incomplete_persisted_glossary_is_a_miss_and_warmup_starts()
    {
        var store = new FakeStore();
        store.SaveIncomplete("French");
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(store, generator);

        Assert.False(service.TryGetEntries("French", out _));
        Assert.Equal(1, generator.CallCount);
    }

    [Fact]
    public async Task An_unknown_language_starts_exactly_one_shared_warmup()
    {
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(new FakeStore(), generator);

        for (var index = 0; index < 3; index++)
            Assert.False(service.TryGetEntries("French", out _));

        Assert.Equal(1, generator.CallCount);
        generator.Complete(CompleteGlossary("sens"));
        await WaitForWarmupAsync(service, "French");

        Assert.True(service.TryGetEntries("French", out var entries));
        Assert.Equal("sens", entries[("は", "助詞")].Meaning);
        Assert.Equal(1, generator.CallCount);
    }

    [Fact]
    public async Task A_completed_warmup_is_persisted_for_the_next_restart()
    {
        var store = new FakeStore();
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(store, generator);

        service.TryGetEntries("Korean", out _);
        generator.Complete(CompleteGlossary("뜻"));
        await WaitForWarmupAsync(service, "Korean");

        var saved = Assert.Single(store.Saved);
        Assert.Equal("Korean", saved.Language);
        Assert.Equal(BasicParticleCatalog.EntryCount, saved.Entries.Count);
    }

    [Fact]
    public async Task An_incomplete_generation_is_never_cached_or_persisted_and_backs_off()
    {
        var clock = new ManualClock();
        var store = new FakeStore();
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(store, generator, clock: clock);

        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        generator.Complete(SixteenEntries());
        await WaitForWarmupAsync(service, "Thai");

        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        Assert.Empty(store.Saved);
        Assert.Equal(1, generator.CallCount);

        // Still inside the cooldown window: no new attempt.
        clock.Advance(ParticleGlossaryService.FailureCooldown - TimeSpan.FromSeconds(1));
        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        Assert.Equal(1, generator.CallCount);

        // After the cooldown expires a new attempt is allowed.
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        Assert.Equal(2, generator.CallCount);
    }

    [Fact]
    public async Task A_failed_warmup_is_silent_and_backs_off()
    {
        var clock = new ManualClock();
        var store = new FakeStore();
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(store, generator, clock: clock);

        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        generator.Fail();
        await WaitForWarmupAsync(service, "Thai");

        Assert.Empty(store.Saved);
        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        Assert.Equal(1, generator.CallCount);
        Assert.False(service.IsCached("Thai"));
    }

    [Fact]
    public async Task A_changed_configuration_fingerprint_clears_the_cooldown_immediately()
    {
        var clock = new ManualClock();
        var generator = new FakeGenerator();
        using var service = new ParticleGlossaryService(new FakeStore(), generator, clock: clock);

        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        generator.Fail();
        await WaitForWarmupAsync(service, "Thai");

        Assert.False(service.TryGetEntries("Thai", "config-a", out _));
        Assert.Equal(1, generator.CallCount);

        Assert.False(service.TryGetEntries("Thai", "config-b", out _));
        Assert.Equal(2, generator.CallCount);
    }

    [Fact]
    public async Task Disposing_cancels_an_in_flight_warmup_without_caching_or_persisting()
    {
        var store = new FakeStore();
        var generator = new CancellationAwareGenerator();
        var service = new ParticleGlossaryService(store, generator);

        Assert.False(service.TryGetEntries("French", out _));
        var pending = service.PendingWarmup("French");
        service.Dispose();

        Assert.NotNull(pending);
        await pending;
        Assert.Empty(store.Saved);
        Assert.False(service.IsCached("French"));
        Assert.False(service.TryGetEntries("French", out _));
        Assert.Equal(1, generator.CallCount);
    }

    private static async Task WaitForWarmupAsync(ParticleGlossaryService service, string language)
    {
        if (service.PendingWarmup(language) is { } pending)
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> CompleteGlossary(string meaning)
        => BasicParticleCatalog.Keys.ToDictionary(
            key => key,
            key => new BasicParticleEntry(key.Surface, key.Pos1, "pos", meaning, "grammar"));

    private static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> SixteenEntries()
        => BasicParticleCatalog.Keys.Take(16).ToDictionary(
            key => key,
            key => new BasicParticleEntry(key.Surface, key.Pos1, "pos", "meaning", "grammar"));

    internal sealed class FakeStore : IParticleGlossaryStore
    {
        private readonly Dictionary<string, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>> _files =
            new(StringComparer.Ordinal);

        public int LoadCount { get; private set; }

        public List<(string Language, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> Entries)> Saved { get; } = [];

        public void Save(string language, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
        {
            _files[language] = entries;
            Saved.Add((language, entries));
        }

        public void SaveIncomplete(string language)
            => _files[language] = SixteenEntries();

        public bool TryLoad(string language,
            out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
        {
            LoadCount++;
            return _files.TryGetValue(language, out entries!);
        }
    }

    internal sealed class FakeGenerator : IParticleGlossaryGenerator
    {
        private readonly TaskCompletionSource<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> _result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public Task<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> GenerateAsync(
            string explanationLanguage, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return _result.Task;
        }

        public void Complete(IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
            => _result.TrySetResult(entries);

        public void Fail() => _result.TrySetResult(null);

        /// <summary>Simulates the coordinator's disposal token reaching the provider call.</summary>
        public void Cancel() => _result.TrySetCanceled();
    }

    /// <summary>Completes only when the coordinator's disposal token fires, mirroring a real HTTP call.</summary>
    private sealed class CancellationAwareGenerator : IParticleGlossaryGenerator
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> GenerateAsync(
            string explanationLanguage, CancellationToken cancellationToken = default)
        {
            CallCount++;
            var completion =
                new TaskCompletionSource<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            return completion.Task;
        }
    }

    internal sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public override DateTimeOffset GetUtcNow()
            => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(_timestamp);

        public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;
    }
}
