using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LocalSweep;

public partial class ComparisonWindow : Window
{
    private readonly ScanComparison report;
    private readonly Row[] rows;
    private bool changing;
    public bool Keep { get; private set; }

    private sealed record Row(Difference Item)
    {
        public string Name => Item.Name;
        public Candidate File => Item.File;
        public string Label => Item.Label;
        public string SelectionText => Item.Chosen ? "原勾選" : "";
        public string SizeText => Units.Format(File.Size);
        public string Ink => Item.Kind switch {
            ChangeKind.Added => "#2258BF", ChangeKind.Matched => "#00755E",
            ChangeKind.Missing or ChangeKind.Unknown => "#B33545", _ => "#9B5105" };
        public string Tint => Item.Kind switch {
            ChangeKind.Added => "#E6EEFF", ChangeKind.Matched => "#DFF5EE",
            ChangeKind.Missing or ChangeKind.Unknown => "#FFE9ED", _ => "#FFF0D8" };
    }

    public ComparisonWindow(ScanComparison comparison, bool limitedDisk)
    {
        report=comparison;
        rows=report.Changes.OrderByDescending(d=>d.Chosen).ThenBy(d=>d.Kind).Select(d=>new Row(d)).ToArray();
        InitializeComponent();
        Viewport.Fit(this);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        var source=report.Previous;
        ScopeText.Text=source.Root;
        ScopeText.ToolTip=source.Root;
        PreviousCount.Text=$"上次候選  ·  {report.BeforeCount:N0} 個";
        PreviousSize.Text=Units.Format(report.BeforeBytes);
        OriginalSelection.Text=$"原勾選 {source.Selection.Entries.Length:N0} 個  ·  {Units.Format(source.Selection.Total)}";
        NextCount.Text=$"本次候選  ·  {report.AfterCount:N0} 個";
        NextSize.Text=Units.Format(report.AfterBytes);
        NetChange.Text=report.Delta==0 ? "候選總量不變" :
            $"候選{(report.Delta>0 ? "增加" : "減少")} {Units.Format(Math.Abs(report.Delta))}";
        KeepCount.Text=$"原勾選中相符  ·  {report.KeepCount:N0} 個";
        KeepSize.Text=Units.Format(report.KeepBytes);
        LostSelection.Text=$"不保留 {source.Selection.Entries.Length-report.KeepCount:N0} 個  ·  {Units.Format(source.Selection.Total-report.KeepBytes)}";
        Breakdown.Text=$"新增 {report.AddedCount:N0} 個（{Units.Format(report.AddedBytes)}）   ·   " +
            $"仍符合但有變更 {report.ChangedCount:N0} 個（{Units.Format(report.ChangedBefore)} → {Units.Format(report.ChangedAfter)}）   ·   " +
            $"未再列入 {report.AbsentCount:N0} 個（原 {Units.Format(report.AbsentBytes)}）";
        var warnings=new List<string>();
        if (!report.CanApply) warnings.Add($"本次讀取失敗 {report.Next.ReadErrors} 項，無法確認 {rows.Count(r=>r.Item.Kind==ChangeKind.Unknown)} 個。結果僅供檢視，請取消後重試。");
        if (source.Source.ReadErrors>0) warnings.Add("上次預覽讀取不完整，新增僅代表上次未列出。");
        if (source.Source.Skipped+report.Next.Skipped>0)
            warnings.Add($"上次略過 {source.Source.Skipped:N0} 項，本次略過 {report.Next.Skipped:N0} 項。");
        if (limitedDisk) warnings.Add("磁碟分析不完整，以下僅比較清理候選。");
        Coverage.Text=string.Join(" ",warnings);
        Coverage.Visibility=warnings.Count>0 ? Visibility.Visible : Visibility.Collapsed;

        KeepMatches.IsEnabled=report.CanApply && report.KeepCount>0;
        SelectAgain.IsEnabled=report.CanApply;
        KeepMatches.ToolTip=!report.CanApply ? "本次比較不完整，請取消後重試。" : report.KeepCount==0
            ? "原勾選中沒有相符項目。" : "複查所有相符項目後再保留勾選，包含篩選外的項目。";
        SelectAgain.ToolTip=report.CanApply ? "套用新候選並清空全部勾選。" : KeepMatches.ToolTip;
        ActionHint.Text=!report.CanApply ? "無法套用，原掃描及勾選均保留。" : report.KeepCount==0
            ? "沒有可保留的勾選。選「全部重新選擇」可套用新清單。"
            : "確認後會再核對相符項目。篩選只影響顯示，取消會保留原清單。";
        RefreshGroups();
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (!report.CanApply) return;
        Keep=sender==KeepMatches;
        DialogResult=true;
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || changing) return;
        if (sender==ChosenOnly) RefreshGroups();
        else FilterRows();
    }

    private IEnumerable<Row> Subset() => ChosenOnly.IsChecked==true ? rows.Where(r=>r.Item.Chosen) : rows;

    private void RefreshGroups()
    {
        changing=true;
        int previous=Math.Max(0,ChangeFilter.SelectedIndex);
        var set=Subset().ToArray();
        string[] titles=["新增候選","已變更","不再符合","已不存在","已略過","無法確認","資料相符"];
        var labels=new List<string> { $"全部狀態  ·  {set.Length:N0} 個" };
        foreach (var kind in Enum.GetValues<ChangeKind>())
        {
            var group=set.Where(r=>r.Item.Kind==kind).ToArray();
            labels.Add($"{titles[(int)kind]}  ·  {group.Length:N0} 個  ·  {Units.Format(group.Sum(r=>r.File.Size))}");
        }
        ChangeFilter.ItemsSource=labels;
        ChangeFilter.SelectedIndex=previous;
        changing=false;
        FilterRows();
    }

    private void FilterRows()
    {
        int index=ChangeFilter.SelectedIndex;
        var show=Subset().Where(r=>index<=0 || (int)r.Item.Kind==index-1).ToArray();
        Differences.ItemsSource=show;
        Differences.SelectedIndex=show.Length==0 ? -1 : 0;
        NoChanges.Visibility=show.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        ListSummary.Text=$"顯示 {show.Length:N0} 個  ·  上次 {Units.Format(show.Sum(r=>r.Item.Before?.Size ?? 0))}  →  本次 {Units.Format(show.Sum(r=>r.Item.After?.Size ?? 0))}";
        ShowDetail();
    }

    private void SelectDifference(object sender, SelectionChangedEventArgs e) => ShowDetail();

    private void ShowDetail()
    {
        bool has=Differences.SelectedItem!=null;
        SelectedDetail.Visibility=has ? Visibility.Visible : Visibility.Collapsed;
        NoDetails.Visibility=has ? Visibility.Collapsed : Visibility.Visible;
        if (Differences.SelectedItem is not Row row) return;
        var change=row.Item;
        DetailName.Text=row.Name;
        DetailPath.Text=row.File.Path;
        DetailState.Text=row.Label;
        DetailState.Foreground=(Brush)new BrushConverter().ConvertFromString(row.Ink)!;
        Values.ShowValues(change.Before,change.After ?? change.Observation?.Current,
            change.After==null ? change.Observation?.Eligible : true,change.Reason,true);
        Decision.Text=change.CanKeep ? "可保留勾選。屬性相符不保證檔案內容相同。" :
            change.Chosen ? "原已勾選。本次狀態不同，套用新清單後不會保留此勾選。" :
            change.After==null ? "此項目未列入本次候選。" : "套用新清單後，此項目預設未勾選。";
        SelectedDetail.ScrollToTop();
    }
}
