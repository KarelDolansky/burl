using System.Text.Json;
using System.Text.Json.Serialization;

namespace Burl.Benchmarks.Results;

/// <summary>One timed operation.</summary>
/// <param name="Name">Stable name; runs are compared by it.</param>
/// <param name="Milliseconds">Median duration.</param>
/// <param name="TargetMilliseconds">Upper limit from the plan, if the operation has one.</param>
public sealed record Measurement(string Name, double Milliseconds, double? TargetMilliseconds = null)
{
    [JsonIgnore]
    public bool MissesTarget => TargetMilliseconds is { } target && Milliseconds > target;
}

/// <summary>The results of one benchmark run, as stored in the workflow artifact.</summary>
public sealed record ResultFile(IReadOnlyList<Measurement> Measurements)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static ResultFile Read(string path) =>
        JsonSerializer.Deserialize<ResultFile>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException($"{path} holds no benchmark results.");

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Both files' measurements together; a name in both keeps the later one.</summary>
    public static ResultFile Merge(params IEnumerable<ResultFile> files) =>
        new(files.SelectMany(f => f.Measurements).GroupBy(m => m.Name, StringComparer.Ordinal).Select(g => g.Last()).ToList());
}
