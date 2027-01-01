using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Updates;
using KotobaSenpai.Platform.Windows.Updates;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "KotobaSenpai-update-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("A verified installer test payload.");
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly UpdateSignatureVerifier _verifier;

    public AppUpdateTests()
    {
        var spki = _signingKey.ExportSubjectPublicKeyInfo();
        var keyId = UpdateSignatureVerifier.ComputeKeyId(spki);
        var policy = new UpdateTrustPolicy(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [keyId] = _signingKey.ExportSubjectPublicKeyInfoPem(),
        });
        _verifier = new UpdateSignatureVerifier(policy);
    }

    [Theory]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("1.2.0", "1.1.9", true)]
    [InlineData("v1.0.1", "1.0.1", false)]
    [InlineData("v1.0.0", "1.0.1", false)]
    public async Task Checks_numeric_versions_without_downgrading(string tag, string current, bool available)
    {
        using var source = Source((request, _) =>
        {
            Assert.Equal("https://api.github.com/repos/TreatTrick/KotobaSenpai/releases/latest", request.RequestUri!.AbsoluteUri);
            Assert.Contains("KotobaSenpai/", request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(JsonResponse(ReleaseJson(tag)));
        });
        var release = await source.CheckAsync(Version.Parse(current), CancellationToken.None);
        Assert.Equal(available, release is not null);
    }

    [Fact]
    public void Shared_http_client_includes_kotobasenpai_user_agent()
    {
        using var handle = new AppUpdateHttpClient();
        Assert.Contains(
            handle.Client.DefaultRequestHeaders.UserAgent,
            token => string.Equals(token.Product?.Name, "KotobaSenpai", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("draft")]
    [InlineData("tag")]
    [InlineData("double-prefix")]
    [InlineData("leading-zero")]
    [InlineData("name")]
    [InlineData("url")]
    [InlineData("digest")]
    [InlineData("missing")]
    [InlineData("missing-sig")]
    [InlineData("sig-url")]
    [InlineData("sig-size")]
    [InlineData("json")]
    public async Task Rejects_unusable_or_untrusted_release_metadata(string defect)
    {
        var json = ReleaseJson("v1.10.0", defect);
        using var source = Source((_, _) => Task.FromResult(JsonResponse(json)));
        var failure = await Assert.ThrowsAsync<AppUpdateException>(() => source.CheckAsync(new(1, 0, 0), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateReleaseUnavailable, failure.ErrorCode);
    }

    [Theory]
    [InlineData(403, ErrorCodes.AppUpdateRateLimited)]
    [InlineData(429, ErrorCodes.AppUpdateRateLimited)]
    [InlineData(404, ErrorCodes.AppUpdateReleaseUnavailable)]
    public async Task Distinguishes_release_errors_from_an_up_to_date_result(int status, string code)
    {
        using var source = Source((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        var failure = await Assert.ThrowsAsync<AppUpdateException>(() => source.CheckAsync(new(1, 0, 0), CancellationToken.None));
        Assert.Equal(code, failure.ErrorCode);
    }

    [Fact]
    public async Task Downloads_then_verifies_before_exposing_an_executable()
    {
        var (release, signatureBytes) = CreateSignedRelease();
        using var source = Source((request, _) =>
        {
            if (request.RequestUri == release.SignatureUri)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signatureBytes) });
            Assert.Equal(release.DownloadUri, request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        });
        var stages = new List<AppUpdateProgress>();
        var result = await source.DownloadAsync(release, new ImmediateProgress(stages.Add), CancellationToken.None);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(result.InstallerPath));
        Assert.NotNull(result.SignaturePath);
        Assert.Equal(signatureBytes, await File.ReadAllBytesAsync(result.SignaturePath));
        Assert.Contains(stages, value => value.IsVerifying);
        Assert.Empty(Directory.GetFiles(_directory, "*.partial", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("tampered-signature")]
    [InlineData("wrong-key")]
    [InlineData("unknown-key-id")]
    [InlineData("replay-version")]
    [InlineData("unconfigured-policy")]
    public async Task Rejects_untrusted_signatures_before_downloading_the_installer(string defect)
    {
        var release = CreateRelease();
        byte[] sigBytes;
        UpdateSignatureVerifier verifier = _verifier;
        if (defect == "wrong-key")
        {
            using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            sigBytes = Encoding.UTF8.GetBytes(UpdateSignatureVerifier.CreateDetachedSignatureJson(release, otherKey));
        }
        else if (defect == "unknown-key-id")
        {
            var json = UpdateSignatureVerifier.CreateDetachedSignatureJson(release, _signingKey)
                .Replace(UpdateSignatureVerifier.ComputeKeyId(_signingKey.ExportSubjectPublicKeyInfo()), "0000000000000000", StringComparison.Ordinal);
            sigBytes = Encoding.UTF8.GetBytes(json);
        }
        else if (defect == "replay-version")
        {
            var olderRelease = CreateRelease("v1.9.0", new(1, 9, 0));
            sigBytes = SignBytes(olderRelease);
        }
        else if (defect == "tampered-signature")
        {
            var json = UpdateSignatureVerifier.CreateDetachedSignatureJson(release, _signingKey);
            sigBytes = Encoding.UTF8.GetBytes(json.Replace("ecdsa-p256-sha256", "ecdsa-p256-sha256 ", StringComparison.Ordinal));
        }
        else
        {
            sigBytes = SignBytes(release);
            verifier = new UpdateSignatureVerifier(new UpdateTrustPolicy(new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        release = release with { SignatureSize = sigBytes.Length };
        var installerRequested = false;
        using var source = Source((request, _) =>
        {
            if (request.RequestUri == release.SignatureUri)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(sigBytes) });
            installerRequested = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        }, verifier);

        var failure = await Assert.ThrowsAsync<AppUpdateException>(
            () => source.DownloadAsync(release, new ImmediateProgress(_ => { }), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, failure.ErrorCode);
        Assert.False(installerRequested, "The installer binary must never be downloaded after signature verification fails.");
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    public async Task Corrupted_downloads_never_become_installers(string defect)
    {
        var (release, signatureBytes) = CreateSignedRelease();
        var bytes = defect == "short" ? Payload[..^1] : defect == "long" ? Payload.Concat(new byte[] { 0 }).ToArray() : new byte[Payload.Length];
        using var source = Source((request, _) =>
        {
            if (request.RequestUri == release.SignatureUri)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signatureBytes) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        });
        var failure = await Assert.ThrowsAsync<AppUpdateException>(() => source.DownloadAsync(release, new ImmediateProgress(_ => { }), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, failure.ErrorCode);
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancelling_a_body_read_removes_the_partial_file_and_allows_retry()
    {
        var (release, signatureBytes) = CreateSignedRelease();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var source = Source((request, _) =>
        {
            if (request.RequestUri == release.SignatureUri)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signatureBytes) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ++calls == 1 ? new StreamContent(new WaitingStream(entered)) : new ByteArrayContent(Payload),
            });
        });
        var download = source.DownloadAsync(release, new ImmediateProgress(_ => { }), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        var retry = await source.DownloadAsync(release, new ImmediateProgress(_ => { }), CancellationToken.None);
        Assert.True(File.Exists(retry.InstallerPath));
    }

    [Fact]
    public async Task Installer_revalidates_the_file_and_signature_before_launching()
    {
        Directory.CreateDirectory(_directory);
        var (release, signatureBytes) = CreateSignedRelease();
        var path = Path.Combine(_directory, release.InstallerName);
        var sigPath = path + ".sig";
        await File.WriteAllBytesAsync(path, Payload);
        await File.WriteAllBytesAsync(sigPath, signatureBytes);
        ProcessStartInfo? launched = null;
        var installDirectory = Path.Combine(_directory, "Installed app with spaces");
        var installer = new InnoSetupUpdateInstaller(
            installDirectory, () => installDirectory + Path.DirectorySeparatorChar, info => launched = info, _verifier, () => false);
        await installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None);
        Assert.NotNull(launched);
        Assert.False(launched.UseShellExecute);
        Assert.Equal(path, launched.FileName);
        Assert.Contains("/SILENT", launched.ArgumentList);
        Assert.Contains("/NORESTART", launched.ArgumentList);
        Assert.Contains("/APPUPDATE=1", launched.ArgumentList);
        Assert.Contains($"/UPDATEPID={Environment.ProcessId}", launched.ArgumentList);
        Assert.Contains("/DIR=" + installDirectory, launched.ArgumentList);
        Assert.DoesNotContain("/FORCECLOSEAPPLICATIONS", launched.ArgumentList);

        launched = null;
        await File.WriteAllBytesAsync(path, new byte[Payload.Length]);
        var hashFailure = await Assert.ThrowsAsync<AppUpdateException>(() => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, hashFailure.ErrorCode);
        Assert.Null(launched);

        await File.WriteAllBytesAsync(path, Payload);
        File.Delete(sigPath);
        var missingSigFailure = await Assert.ThrowsAsync<AppUpdateException>(() => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, missingSigFailure.ErrorCode);
        Assert.Null(launched);

        await File.WriteAllTextAsync(sigPath, "{\"format\":\"invalid\"}");
        var badSigFailure = await Assert.ThrowsAsync<AppUpdateException>(() => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, badSigFailure.ErrorCode);
        Assert.Null(launched);
    }

    [Fact]
    public async Task Installer_blocks_automatic_silent_updates_while_running_elevated()
    {
        Directory.CreateDirectory(_directory);
        var (release, signatureBytes) = CreateSignedRelease();
        var path = Path.Combine(_directory, release.InstallerName);
        var sigPath = path + ".sig";
        await File.WriteAllBytesAsync(path, Payload);
        await File.WriteAllBytesAsync(sigPath, signatureBytes);
        var launched = false;
        var installer = new InnoSetupUpdateInstaller(
            _directory, () => _directory, _ => launched = true, _verifier, () => true);

        Assert.True(installer.IsBlockedByElevation);
        Assert.False(installer.IsAvailable);
        var failure = await Assert.ThrowsAsync<AppUpdateException>(
            () => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateInstallElevated, failure.ErrorCode);
        Assert.False(launched);
    }

    [Fact]
    public async Task Installer_rejects_update_when_authenticode_verification_is_required_and_fails()
    {
        Directory.CreateDirectory(_directory);
        var (release, signatureBytes) = CreateSignedRelease();
        var path = Path.Combine(_directory, release.InstallerName);
        var sigPath = path + ".sig";
        await File.WriteAllBytesAsync(path, Payload);
        await File.WriteAllBytesAsync(sigPath, signatureBytes);
        var spki = _signingKey.ExportSubjectPublicKeyInfo();
        var keyId = UpdateSignatureVerifier.ComputeKeyId(spki);
        var policy = new UpdateTrustPolicy(
            new Dictionary<string, string>(StringComparer.Ordinal) { [keyId] = _signingKey.ExportSubjectPublicKeyInfoPem() },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ABCDEF" });
        var verifier = new UpdateSignatureVerifier(policy, new RejectingAuthenticodeVerifier());
        var launched = false;
        var installer = new InnoSetupUpdateInstaller(
            _directory, () => _directory, _ => launched = true, verifier, () => false);

        var failure = await Assert.ThrowsAsync<AppUpdateException>(
            () => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateVerificationFailed, failure.ErrorCode);
        Assert.False(launched);
    }

    [Fact]
    public void Production_trust_policy_embeds_valid_ecdsa_public_keys_matching_their_key_ids()
    {
        var policy = UpdateTrustPolicy.Production;
        Assert.True(policy.HasTrustedSigningKeys);

        foreach (var (keyId, pem) in policy.TrustedPublicKeysPem)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(pem);
            var computed = UpdateSignatureVerifier.ComputeKeyId(ecdsa.ExportSubjectPublicKeyInfo());
            Assert.Equal(keyId, computed);
        }
    }

    [Fact]
    public void Windows_authenticode_verifier_rejects_an_unsigned_file()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "unsigned.exe");
        File.WriteAllBytes(path, Payload);

        var verified = WindowsAuthenticodeVerifier.Instance.TryVerify(
            path,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "001122334455" },
            out var reason);

        Assert.False(verified);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public async Task Development_directories_cannot_launch_installers()
    {
        var launched = false;
        var installer = new InnoSetupUpdateInstaller(_directory, () => _directory + "-installed", _ => launched = true, _verifier, () => false);
        Assert.False(installer.IsAvailable);
        Assert.False(installer.IsBlockedByElevation);
        var failure = await Assert.ThrowsAsync<AppUpdateException>(() => installer.LaunchAsync(new(CreateRelease(), "unused"), CancellationToken.None));
        Assert.Equal(ErrorCodes.AppUpdateInstallUnavailable, failure.ErrorCode);
        Assert.False(launched);
    }

    [Fact]
    public async Task A_cancelled_handoff_or_missing_file_never_starts_the_installer()
    {
        Directory.CreateDirectory(_directory);
        var (release, signatureBytes) = CreateSignedRelease();
        var path = Path.Combine(_directory, release.InstallerName);
        var sigPath = path + ".sig";
        await File.WriteAllBytesAsync(path, Payload);
        await File.WriteAllBytesAsync(sigPath, signatureBytes);
        var launched = false;
        var installer = new InnoSetupUpdateInstaller(_directory, () => _directory, _ => launched = true, _verifier, () => false);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.LaunchAsync(new(release, path, sigPath), cancellation.Token));
        Assert.False(launched);
        File.Delete(path);
        await Assert.ThrowsAsync<FileNotFoundException>(() => installer.LaunchAsync(new(release, path, sigPath), CancellationToken.None));
        Assert.False(launched);
    }

    private GitHubAppUpdateSource Source(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        UpdateSignatureVerifier? verifier = null)
        => new(new HttpClient(new CallbackHandler(send)), _directory, ownsHttpClient: true, verifier ?? _verifier);

    private AppRelease CreateRelease(string tag = "v1.10.0", Version? version = null)
        => CreateSignedRelease(tag, version).Release;

    private (AppRelease Release, byte[] SignatureBytes) CreateSignedRelease(string tag = "v1.10.0", Version? version = null)
    {
        var resolvedVersion = version ?? new Version(1, 10, 0);
        var name = $"KotobaSenpai-{resolvedVersion.ToString(3)}-win-x64-Setup.exe";
        var baseRelease = new AppRelease(
            tag,
            resolvedVersion,
            "Release notes.",
            new($"https://github.com/TreatTrick/KotobaSenpai/releases/download/{tag}/{name}"),
            Payload.Length,
            Convert.ToHexString(SHA256.HashData(Payload)),
            new($"https://github.com/TreatTrick/KotobaSenpai/releases/download/{tag}/{name}.sig"),
            1);
        var sigBytes = SignBytes(baseRelease);
        return (baseRelease with { SignatureSize = sigBytes.Length }, sigBytes);
    }

    private byte[] SignBytes(AppRelease release)
        => Encoding.UTF8.GetBytes(UpdateSignatureVerifier.CreateDetachedSignatureJson(release, _signingKey));

    private string ReleaseJson(string tag, string? defect = null)
    {
        var version = tag.TrimStart('v');
        var name = $"KotobaSenpai-{version}-win-x64-Setup.exe";
        var sigName = name + ".sig";
        var sigSize = defect == "sig-size" ? UpdateSignatureVerifier.MaxSignatureFileBytes + 1 : 180L;
        var assets = new List<object>();
        if (defect != "missing")
        {
            assets.Add(new
            {
                name = defect == "name" ? "source.zip" : name,
                state = "uploaded",
                size = Payload.Length,
                digest = defect == "digest" ? null : "sha256:" + Convert.ToHexString(SHA256.HashData(Payload)),
                browser_download_url = defect == "url" ? "https://example.com/installer.exe"
                    : $"https://github.com/TreatTrick/KotobaSenpai/releases/download/{tag}/{name}",
            });
        }
        if (defect != "missing-sig" && defect != "missing")
        {
            assets.Add(new
            {
                name = sigName,
                state = "uploaded",
                size = sigSize,
                browser_download_url = defect == "sig-url" ? "https://example.com/installer.exe.sig"
                    : $"https://github.com/TreatTrick/KotobaSenpai/releases/download/{tag}/{sigName}",
            });
        }
        return defect == "json" ? "invalid JSON" : JsonSerializer.Serialize(new
        {
            tag_name = defect == "tag" ? "v1.10.0-preview" : defect == "double-prefix" ? "vv1.10.0"
                : defect == "leading-zero" ? "v01.10.0" : tag,
            draft = defect == "draft",
            prerelease = defect == "preview",
            body = "Release notes.",
            assets,
        });
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    private sealed class CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
    private sealed class RejectingAuthenticodeVerifier : IAuthenticodeVerifier
    {
        public bool TryVerify(string filePath, IReadOnlySet<string> trustedThumbprints, out string? failureReason)
        {
            failureReason = "Simulated untrusted Authenticode signature.";
            return false;
        }
    }
    private sealed class ImmediateProgress(Action<AppUpdateProgress> report) : IProgress<AppUpdateProgress>
    {
        public void Report(AppUpdateProgress value) => report(value);
    }
    private sealed class WaitingStream(TaskCompletionSource entered) : MemoryStream
    {
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    public void Dispose()
    {
        _signingKey.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
