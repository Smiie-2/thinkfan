using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThinkFan.WriteTest;

/// <summary>Writes write-test-report.json and write-test-report.zip next to the working directory.</summary>
public static class ReportWriter
{
    /// <summary>File name of the JSON report.</summary>
    public const string JsonFileName = "write-test-report.json";

    /// <summary>File name of the zip that is sent back.</summary>
    public const string ZipFileName = "write-test-report.zip";

    /// <summary>Serializer settings, shared by the writer and the tests that round-trip a report.</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Serialises a report to JSON text.</summary>
    public static string ToJson(WriteTestReport report) =>
        JsonSerializer.Serialize(report, SerializerOptions);

    /// <summary>Reads a report back from JSON text (used by the round-trip test).</summary>
    public static WriteTestReport? FromJson(string json) =>
        JsonSerializer.Deserialize<WriteTestReport>(json, SerializerOptions);

    /// <summary>
    /// Writes the JSON report and a zip containing it. Overwrites both files.
    /// </summary>
    /// <returns>The two paths written.</returns>
    public static (string JsonPath, string ZipPath) Write(WriteTestReport report, string directory)
    {
        var jsonPath = Path.Combine(directory, JsonFileName);
        var zipPath = Path.Combine(directory, ZipFileName);

        File.WriteAllText(jsonPath, ToJson(report));

        if (File.Exists(zipPath)) File.Delete(zipPath);
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(jsonPath, JsonFileName, CompressionLevel.Optimal);
        }

        return (jsonPath, zipPath);
    }
}
