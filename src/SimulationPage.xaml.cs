using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LocalSweep;

public sealed record SimulationRow(PlanItem Item, PolicyResult Result)
{
    public Candidate File => Item.File;
    public string Name => Path.GetFileName(File.Path);
    public string Amount => Units.Format(File.Size);
    private string? Skip => Item.SkipReason(Result.Policy,Result.Cutoff);
    public bool Included => Skip==null;
    public string Decision => Included ? "納入" : "未納入";
    public string Reason => Skip ?? Item.Explanation;
    public string DecisionInk => Included ? "#05715F" : "#74502C";
    public string Ink => Item.Impact switch
    {
        Impact.Rebuildable => "#03715B", Impact.Confirm => "#805900",
        Impact.Preserve => "#A14409", _ => "#AA273C"
    };
    public string Tint => Item.Impact switch
    {
        Impact.Rebuildable => "#DEF6EE", Impact.Confirm => "#FFF5CF",
        Impact.Preserve => "#FFEBDA", _ => "#FFE4E8"
    };
    public string Details
    {
        get
        {
            var notes=new[]{Reason,Item.Explanation,File.Rule.Reason}.Distinct(StringComparer.Ordinal);
            return $"{File.Rule.Category}   ·   {Item.ImpactLabel}   ·   {Decision}\n{string.Join("\n",notes)}\n\n" +
                $"掃描大小   {File.Size:N0} 位元組\n" +
                $"掃描時建立時間   {File.Created.ToLocalTime():yyyy/MM/dd HH:mm:ss.fffffff zzz}\n" +
                $"掃描時最後修改   {File.Modified.ToLocalTime():yyyy/MM/dd HH:mm:ss.fffffff zzz}\n" +
                $"兩個時間都須早於 {Result.Cutoff.ToLocalTime():yyyy/MM/dd HH:mm:ss.fffffff zzz}。";
        }
    }
}

public partial class SimulationPage : UserControl
{
    private sealed record CategoryView(PlanCategory Group)
    {
        public string Name => Group.Name;
        public string Amount => Units.Format(Group.Bytes);
        public double Share => Group.Share;
        public string Summary => $"納入 {Group.Count:N0} / {Group.TotalCount:N0} 個   ·   共 {Units.Format(Group.TotalBytes)}";
        public string Hint => $"{Name}\n納入 {Group.Bytes:N0} B\n未納入 {Group.SkippedCount:N0} 個，{Group.SkippedBytes:N0} B";
    }

    private ReviewSummary? source;
    private CleanupPlan? plan;
    private int selected=1;
    internal int StrategyIndex => selected;
    internal bool CanExecuteCleanup { get; set; }
    private int errors;
    private bool updating;
    private string? notice;
    private SimulationRow[] rows=[];

    public SimulationPage() => InitializeComponent();

    internal void Reset()
    {
        if (source==null) return;
        source=null;
        plan=null;
        rows=[];
        Details.DataContext=null;
        Groups.ItemsSource=null;
        PlanRows.ItemsSource=null;
        Query.Clear();
    }

    internal void ShowPlan(ReviewModel review, int readErrors)
    {
        var current=review.CurrentReview;
        if (source==current) return;
        source=current;
        errors=readErrors;
        notice=null;
        plan=review.LastSimulation ?? review.Estimate(DateTime.UtcNow);
        if (plan.CompletedAt==null) selected=1;
        var options=plan.Options;
        SetCard(options[0],ConservativeBytes,ConservativeCount,ConservativeBar);
        SetCard(options[1],StandardBytes,StandardCount,StandardBar);
        SetCard(options[2],DeepBytes,DeepCount,DeepBar);
        void SetCard(PolicyResult result,TextBlock amount,TextBlock count,ProgressBar bar)
        {
            amount.Text=Units.Format(result.Bytes);
            amount.ToolTip=$"{result.Bytes:N0} 位元組";
            count.Text=$"{result.Count:N0} 個";
            bar.Value=plan.Total==0 ? 0 : (double)result.Bytes/plan.Total;
        }
        SelectedCount.Text=$"已勾選 {plan.Rows.Length:N0} 個";
        SelectedBytes.Text=Units.Format(plan.Total);
        SelectedBytes.ToolTip=$"{plan.Total:N0} 位元組";
        RunSimulation.IsEnabled=plan.Rows.Length>0;
        RunSimulation.Content=plan.CompletedAt==null ? "開始演練" : "重新演練";
        RunSimulation.ToolTip=RunSimulation.IsEnabled ? "重新核對所有勾選項目並產生唯讀報告。" : "請先在清理預覽勾選檔案。";
        ReviewAction.Content=RunSimulation.IsEnabled ? "核對清單" : "清理預覽";
        RenderPolicy(true);
    }

    private void Choose(object sender,RoutedEventArgs e)
    {
        if (plan==null) return;
        selected=sender==Conservative ? 0 : sender==Standard ? 1 : 2;
        RenderPolicy(false);
    }

    private void RenderPolicy(bool reset)
    {
        if (plan==null) return;
        void Mark(Button card,TextBlock icon,ProgressBar bar,int index)
        {
            bool active=selected==index;
            card.Tag=active ? "active" : null;
            icon.Visibility=active ? Visibility.Visible : Visibility.Hidden;
            bar.Foreground=active ? (Brush)FindResource("Blue") : Brushes.LightSteelBlue;
            var item=plan.Options[index];
            System.Windows.Automation.AutomationProperties.SetName(card,
                $"{item.Policy.Name}，{item.Count:N0} 個，{Units.Format(item.Bytes)}"+(active ? "，已選取" : ""));
        }
        Mark(Conservative,ConservativeMark,ConservativeBar,0);
        Mark(Standard,StandardMark,StandardBar,1);
        Mark(Deep,DeepMark,DeepBar,2);
        var result=plan.Options[selected];
        PrepareCleanup.IsEnabled=CanExecuteCleanup && plan.CompletedAt.HasValue && result.Count>0;
        PrepareCleanup.Style=(Style)FindResource(PrepareCleanup.IsEnabled ? "Main" : "Outline");
        RunSimulation.Style=(Style)FindResource(PrepareCleanup.IsEnabled ? "Outline" : "Main");
        PrepareCleanup.ToolTip=!CanExecuteCleanup ? "此視窗只提供預覽。" :
            plan.CompletedAt==null ? "請先完成唯讀演練。" : result.Count==0 ? "此策略沒有可回收的檔案。" :
            $"檢視{result.Policy.Name}的全部 {result.Count:N0} 個納入項目，確認後才會回收。";
        IncludedCount.Text=$"納入 {result.Count:N0} 個";
        IncludedBytes.Text=Units.Format(result.Bytes);
        IncludedBytes.ToolTip=$"{result.Bytes:N0} 位元組";
        SkippedCount.Text=$"未納入 {plan.Rows.Length-result.Count:N0} 個";
        SkippedBytes.Text=Units.Format(plan.Total-result.Bytes);
        SkippedBytes.ToolTip=$"{plan.Total-result.Bytes:N0} 位元組";
        rows=plan.Rows.Select(item=>new SimulationRow(item,result)).ToArray();
        updating=true;
        try
        {
            var category=reset ? null : (Groups.SelectedItem as CategoryView)?.Name;
            var groups=result.Categories.Select(g=>new CategoryView(g)).ToArray();
            Groups.ItemsSource=groups;
            Groups.SelectedItem=groups.FirstOrDefault(g=>g.Name==category);
            GroupEmpty.Visibility=groups.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            if (reset) { ResultFilter.SelectedIndex=0; Query.Clear(); }
        }
        finally { updating=false; }
        Filter();
        ShowNotice(notice);
    }

    internal void ShowSkipped()
    {
        selected=2;
        RenderPolicy(true);
    }

    internal void ShowNotice(string? message)
    {
        if (plan==null) return;
        notice=message;
        var option=plan.Options[selected];
        var report=plan.CompletedAt.HasValue;
        var state=report ? "演練報告" : "預估";
        var prefix=notice!=null ? notice+(report ? " 保留上次" : "  ") :
            report && option.Count==0 && plan.Rows.Length>0 ? "全部略過，未移動檔案。  " : "";
        RunStatus.Text=prefix+(plan.Rows.Length==0 ? "尚未勾選檔案" :
            $"{state}  ·  {option.Policy.Name}  ·  {plan.AsOf.ToLocalTime():yyyy/MM/dd HH:mm:ss}");
        RunStatus.Foreground=report ? Brushes.Teal : (Brush)FindResource("Blue");
        var notes=new List<string>();
        if (errors>0) notes.Add($"候選讀取失敗 {errors:N0} 項，僅計已讀取的勾選。");
        if (plan.BlockedCount>0) notes.Add($"禁止納入 {plan.BlockedCount:N0} 個。");
        if (option.WarningCount>0) notes.Add($"含 {option.WarningCount:N0} 個建議保留的診斷檔。");
        notes.Add(plan.Rows.Length==0 ? "請先掃描，再到「清理預覽」勾選檔案。" :
            report ? "依逐檔核對結果試算，未更動檔案。" : "開始演練會再核對全部勾選，包含篩選隱藏的項目。");
        RunNote.Text=string.Join(" ",notes);
        RunNote.Foreground=notes.Count>1 ? Brushes.SaddleBrown : (Brush)FindResource("Muted");
    }

    private void ClearCategory(object sender,RoutedEventArgs e) => Groups.SelectedIndex=-1;
    private void CategoryChanged(object sender,SelectionChangedEventArgs e) => Filter();
    private void FilterChanged(object sender,RoutedEventArgs e) => Filter();

    private void ResetClick(object sender,RoutedEventArgs e)
    {
        updating=true;
        try { Query.Clear(); Groups.SelectedIndex=-1; ResultFilter.SelectedIndex=0; }
        finally { updating=false; }
        Filter();
    }

    private void Filter()
    {
        if (updating || plan==null) return;
        ShowList();
        var query=Query.Text;
        var category=(Groups.SelectedItem as CategoryView)?.Name;
        var filter=ResultFilter.SelectedIndex;
        QueryHint.Visibility=query.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        AllCategories.IsEnabled=category!=null;
        var filtered=rows.Where(r=>
            (category==null || r.File.Rule.Category==category) &&
            (filter switch {1=>r.Included,2=>!r.Included,3=>r.Item.Impact==Impact.Blocked,_=>true}) &&
            (r.File.Path.Contains(query,StringComparison.OrdinalIgnoreCase) ||
             r.File.Rule.Category.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        PlanRows.ItemsSource=filtered;
        Empty.Visibility=filtered.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text=rows.Length==0 ? "請先到「清理預覽」勾選檔案。" : "沒有符合的項目，請重設篩選。";
        Subtotal.Text=$"顯示 {filtered.Length:N0} / {rows.Length:N0} 個  ·  小計 {Units.Format(filtered.Sum(r=>r.File.Size))}";
    }

    private void InspectClick(object sender,RoutedEventArgs e)
    {
        if (sender is not Button {DataContext:SimulationRow row}) return;
        Details.DataContext=row;
        Details.Visibility=Visibility.Visible;
        FileList.Visibility=Visibility.Collapsed;
        Back.Focus();
    }

    private void ShowList()
    {
        Details.DataContext=null;
        Details.Visibility=Visibility.Collapsed;
        FileList.Visibility=Visibility.Visible;
    }
    private void BackClick(object sender,RoutedEventArgs e) => ShowList();
}
