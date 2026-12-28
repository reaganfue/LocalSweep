using System.ComponentModel;

namespace LocalSweep;

// Rows are the same instances used in the flat preview, so filtering never owns a second selection.
internal sealed class CategoryNode : INotifyPropertyChanged
{
    public string Name { get; }
    public string Group { get; }
    public CandidateRow[] Rows { get; }
    public CategoryNode[] Children { get; }
    public long Bytes { get; }
    public string Summary => $"{Rows.Length:N0} 個  ·  {Units.Format(Bytes)}";
    public string Hint => $"{Name}　{Summary}　{selectable:N0} 個可勾選";
    public bool CanSelect => selectable>0;
    public bool? Chosen { get; private set; }
    public bool Selected
    {
        get;
        set { if (field!=value) { field=value; PropertyChanged?.Invoke(this,new(nameof(Selected))); } }
    }
    public bool Expanded
    {
        get;
        set { if (field!=value) { field=value; PropertyChanged?.Invoke(this,new(nameof(Expanded))); } }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly int selectable;

    private CategoryNode(string group,string name,CandidateRow[] rows,CategoryNode[] children)
    {
        Group=group;
        Name=name;
        Rows=rows;
        Children=children;
        Bytes=rows.Sum(r=>r.File.Size);
        selectable=rows.Count(r=>r.File.CanSelect);
        Refresh();
    }

    internal void Refresh()
    {
        // A fully checked branch means all eligible rows. Held and analysis-only rows never count.
        int count=Rows.Count(r=>r.Chosen);
        bool? next=count==0 ? false : count==selectable ? true : null;
        if (next==Chosen) return;
        Chosen=next;
        PropertyChanged?.Invoke(this,new(nameof(Chosen)));
    }

    internal static CategoryNode[] Build(CandidateRow[] rows) => rows.GroupBy(r=>r.File.Rule.Group)
        .Select(g=>new CategoryNode(g.Key,g.Key,g.ToArray(),g.GroupBy(r=>r.File.Rule.Category)
            .Select(c=>new CategoryNode(g.Key,c.Key,c.ToArray(),[]))
            .OrderByDescending(c=>c.Bytes).ThenBy(c=>c.Name).ToArray()))
        .OrderByDescending(g=>g.Bytes).ThenBy(g=>g.Name).ToArray();
}
