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

public sealed class CandidateRow(Candidate file, Action<Candidate,bool> update) : INotifyPropertyChanged
{
    public Candidate File { get; } = file;
    public string Volume => Units.Format(File.Size);
    public string Name => Path.GetFileName(File.Path);
    public string Date => File.Modified.ToLocalTime().ToString("yyyy/MM/dd");
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Chosen
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            update(File,value);
            PropertyChanged?.Invoke(this,new(nameof(Chosen)));
        }
    }
}

public sealed class ReviewModel
{
    private Selection selected = new();
    public CandidateRow[] Rows { get; private set; } = [];
    public event Action? Changed;
    public string SelectedSize => Units.Format(selected.Bytes);
    public string SelectedCount => $"已勾選 {selected.Count:N0} 個檔案  ·  所有分類共 {Rows.Length:N0} 個候選";
    public long Total => Rows.Sum(row=>row.File.Size);
    private bool batching;

    public void Reset(Preview? result)
    {
        selected = new();
        Rows = result?.Items.Select(file=>new CandidateRow(file,Change)).ToArray() ?? [];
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
        selected.Set(item,chosen);
        if (!batching) Changed?.Invoke();
    }
}
