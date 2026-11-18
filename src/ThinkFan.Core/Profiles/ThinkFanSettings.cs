using System.Text.Json;
using System.Text.Json.Serialization;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Serialization;

namespace ThinkFan.Core.Profiles;

/// <summary>Persisted user settings: which profiles exist, which is active, and the mode.</summary>
public sealed class ThinkFanSettings
{
    /// <summary>Schema version, so a future release can migrate.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Mode to use at start-up.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<FanMode>))]
    public FanMode Mode { get; set; } = FanMode.Bios;

    /// <summary>Id of the active profile.</summary>
    public string ActiveProfileId { get; set; } = "balanced";

    /// <summary>Fixed level used in <see cref="FanMode.Manual"/>.</summary>
    [JsonConverter(typeof(FanLevelJsonConverter))]
    public FanLevel ManualLevel { get; set; } = FanLevel.Level3;

    /// <summary>User-defined profiles (built-ins are not stored).</summary>
    public List<FanProfile> CustomProfiles { get; set; } = new();

    /// <summary>Temperature at which the failsafe takes over, °C. SPEC: 90 °C -> max.</summary>
    public double FailsafeTemperatureC { get; set; } = 105;

    /// <summary>How long the controller may run without a heartbeat before it hands the fan to the BIOS.</summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 15;

    /// <summary>How often the watchdog re-asserts the level while it owns the fan.</summary>
    public int WatchdogIntervalSeconds { get; set; } = 3;

    /// <summary>JSON options used for settings and profiles.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    /// <summary>Serialises to indented JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Parses settings, returning null on malformed input.</summary>
    public static ThinkFanSettings? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ThinkFanSettings>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>All profiles: built-ins followed by customs, with a custom id never shadowing a built-in.</summary>
    public IEnumerable<FanProfile> AllProfiles()
    {
        foreach (var profile in ProfileLibrary.BuiltIn) yield return profile;

        foreach (var profile in CustomProfiles)
        {
            if (ProfileLibrary.FindBuiltIn(profile.Id) is not null) continue;
            yield return profile;
        }
    }

    /// <summary>Resolves the active profile, falling back to Balanced.</summary>
    public FanProfile ActiveProfile() =>
        AllProfiles().FirstOrDefault(p => string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase))
        ?? ProfileLibrary.Balanced;

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new FanLevelJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter<FanMode>());
        return options;
    }
}
