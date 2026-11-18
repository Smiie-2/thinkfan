using System.Text.Json;
using System.Text.Json.Serialization;
using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Serialization;

/// <summary>
/// Reads/writes <see cref="FanLevel"/> as the plain number TPFanControl.ini uses (0..7, 64, 128),
/// so profiles and imported configs stay human-editable.
/// </summary>
public sealed class FanLevelJsonConverter : JsonConverter<FanLevel>
{
    /// <inheritdoc />
    public override FanLevel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return FanLevel.FromRaw((byte)Math.Clamp(reader.GetInt32(), 0, 255));

        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (string.Equals(text, "BIOS", StringComparison.OrdinalIgnoreCase)) return FanLevel.BiosAuto;
            if (string.Equals(text, "FullSpeed", StringComparison.OrdinalIgnoreCase)) return FanLevel.FullSpeed;
            if (byte.TryParse(text, out var parsed)) return FanLevel.FromRaw(parsed);
            throw new JsonException($"'{text}' is not a fan level.");
        }

        throw new JsonException($"Cannot read a fan level from {reader.TokenType}.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, FanLevel value, JsonSerializerOptions options)
        => writer.WriteNumberValue(value.Raw);
}
