using System.ComponentModel;
using System.IO;

namespace LocalSweep;

public record Volume(string Root, string Label, string Info, long Total, long Free)
{
    public double Percent => Total > 0 ? (Total - Free) * 100d / Total : 0;
    public string Summary => $"已用 {Units.Format(Total - Free)}  /  {Units.Format(Total)}";
    public string Available => $"可用 {Units.Format(Free)}";
    public string Color => Percent >= 90 ? "#E99136" : "#4676F4";

    public static IEnumerable<Volume> Read()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            Volume item;
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady || drive.TotalSize <= 0) continue;
                string kind = drive.DriveType == DriveType.Fixed ? "本機磁碟" : "卸除式磁碟";
                string name = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? kind : drive.VolumeLabel;
                item = new(drive.Name, $"{name} ({drive.Name[..2]})", drive.DriveFormat + "   ·   " + kind,
                    drive.TotalSize, drive.TotalFreeSpace);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            yield return item;
        }
    }
}

public sealed class CandidateRow(Candidate file, Action<Candidate,bool> update, bool chosen = false) : INotifyPropertyChanged
{
    public Candidate File { get; } = file;
    public string Volume => Units.Format(File.Size);
    public string Name => Path.GetFileName(File.Path);
    public string Parent => Path.GetDirectoryName(File.Path) ?? "";
    public string Date => File.Modified.ToLocalTime().ToString("yyyy/MM/dd");
    public string CreatedAt => File.Created == default ? "—" : File.Created.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    public string ModifiedAt => File.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    public string ExactSize => $"{Volume}  ·  {File.Size:N0} 位元組";
    public string Match => File.Rule.Extensions is { } extensions
        ? $"位於指定目錄，符合 {string.Join("、",extensions)} 副檔名條件。"
        : "位於此應用程式的指定快取目錄。";
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Chosen
    {
        get;
        set
        {
            if (value == field || (value && !File.CanSelect)) return;
            field = value;
            update(File,value);
            PropertyChanged?.Invoke(this,new(nameof(Chosen)));
        }
    } = chosen && file.CanSelect;
}

public sealed partial class ReviewModel
{
    private readonly Exclusions exclusions = new();
    private Candidate[] snapshot = [];
    private int generation;
    private Selection selected = new();
    public CandidateRow[] Rows { get; private set; } = [];
    public event Action? Changed;
    public string SelectedSize => Units.Format(selected.Bytes);
    public string SelectedCount => $"已勾選 {selected.Count:N0} 個檔案  ·  所有分類共 {Rows.Length:N0} 個候選";
    public long Total { get; private set; }
    public int Hidden => snapshot.Length - Rows.Length;
    internal bool DeepScan { get; private set; }
    public string[] ExcludedPaths => exclusions.Entries;
    private bool batching;

    public void Reset(Preview? result)
    {
        selected = new();
        DeepScan=result?.Deep==true;
        snapshot = result?.Items ?? [];
        Rebuild();
    }

    public string? Exclude(string path) => ApplyExclusion(exclusions.Add(path));
    internal string? ExcludeRule(string input) => ApplyExclusion(exclusions.AddRule(input));

    private string? ApplyExclusion(string? error)
    {
        if (error == null) Rebuild();
        return error;
    }

    public bool Restore(string path)
    {
        if (!exclusions.Remove(path)) return false;
        Rebuild();
        return true;
    }

    private void Rebuild()
    {
        InvalidateReview();
        int version = ++generation;
        // Discard late WPF updates from a previous scan or a now-hidden row.
        void Update(Candidate file,bool chosen)
        {
            if (version == generation) Change(file,chosen);
        }
        var visible = new List<CandidateRow>();
        foreach (var file in snapshot)
        {
            if (exclusions.Matches(file.Path)) selected.Set(file,false);
            else visible.Add(new CandidateRow(file,Update,selected.Contains(file)));
        }
        Rows = visible.ToArray();
        Total = Rows.Sum(row=>row.File.Size);
        Changed?.Invoke();
    }
    public void SetAll(IEnumerable<CandidateRow> rows, bool value)
    {
        batching = true;
        try { foreach (var row in rows) row.Chosen = value; }
        finally { batching = false; Changed?.Invoke(); }
    }
    private void Change(Candidate item, bool chosen)
    {
        InvalidateReview();
        selected.Set(item,chosen);
        if (!batching) Changed?.Invoke();
    }
}
