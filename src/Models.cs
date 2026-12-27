using System.Globalization;

namespace LocalSweep;

public static class Units
{
    public static string Format(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double number = bytes;
        int index = 0;
        while (number >= 1024 && index < units.Length - 1) { index++; number /= 1024; }
        return number.ToString("0.##", CultureInfo.InvariantCulture) + " " + units[index];
    }

    public static string Coverage(string status) => status switch
    {
        "complete" => "完整", "partial" => "部分掃描", _ => "無法讀取"
    };
}

public record Usage(string Path, long Size, bool IsDir, string Status, long Total)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool Available => Status != "unavailable";
    public string Volume => Available ? Units.Format(Size) : "—";
    public double Ratio => Total > 0 && Available ? 100d * Size / Total : 0;
    public string Share => Total == 0 || !Available ? "—" :
        Ratio is > 0 and < .1 ? "<0.1%" : Ratio.ToString("0.#",CultureInfo.InvariantCulture)+"%";
    public string Kind => Status != "complete" ? Units.Coverage(Status) : IsDir ? "資料夾" : "檔案";
    public string Icon => IsDir ? "\uE8B7" : "\uE8A5";
}
public record Report(string Root, long Size, long Count, string Status, Usage[] Items, Usage[] Large);
public record Rule(string Root, string Category, string Reason, string[]? Extensions = null)
{
    public Impact Impact { get; init; } = Impact.Blocked;
}
public record Candidate(string Path, long Size, DateTime Modified, Rule Rule)
{
    public DateTime Created { get; init; }
    public FileIdentity? Identity { get; init; }
}
public record Preview(Candidate[] Items, int Skipped)
{
    // An unreadable branch makes the preview incomplete. Intentionally skipped links do not.
    public int ReadErrors { get; init; }
}
public record Batch(Report? Disk, Preview? Preview, string? DiskError, string? PreviewError);

public sealed class Selection
{
    private readonly Dictionary<string, long> chosen = new(StringComparer.Ordinal);
    public long Bytes { get; private set; }
    public int Count => chosen.Count;
    public bool Contains(Candidate file) => chosen.ContainsKey(file.Path);
    public void Set(Candidate file, bool selected)
    {
        if (selected && chosen.TryAdd(file.Path, file.Size)) Bytes += file.Size;
        if (!selected && chosen.Remove(file.Path, out var size)) Bytes -= size;
    }
}
