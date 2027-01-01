using System.Text.Json;
using System.Text.Json.Serialization;
using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>Keeps the agent CLI wire contract: <see cref="UiRestoreOutcome"/> serializes as its snake_case value.</summary>
internal sealed class UiRestoreOutcomeJsonConverter : JsonConverter<UiRestoreOutcome>
{
    public override UiRestoreOutcome Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => UiRestoreOutcomes.TryParseWire(reader.GetString())
            ?? throw new JsonException("Unknown UI restore outcome.");

    public override void Write(Utf8JsonWriter writer, UiRestoreOutcome value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToWire());
}
