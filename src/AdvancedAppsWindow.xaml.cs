using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LocalSweep;

public partial class AdvancedAppsWindow : Window
{
    private sealed class Row(RemovalItem item,RemovalCatalog source,bool pending) : INotifyPropertyChanged
    {
        public RemovalItem Item { get; }=item;
        private const string PendingReason="先前已送出，請到 Windows 設定核對，本次工作階段不重送。";
        public bool CanSelect => Item.CanSelect && !pending;
        public string Hint => pending ? PendingReason : Item.CanSelect ?
            $"{Item.Registration?.VersionLabel ?? Item.Version}　·　{Item.Source}" : Item.Restriction;
        private RemovalItem Display=>source.Display(Item);
        public string Size=>Display.Size;
        public string Origin=>Display.SizeSource switch {"Estimated"=>"登錄估值","Measured"=>"目錄量測",_=>""};
        public string Description => string.Join("\n",new[]{pending ? PendingReason : "",RemovalAdvisory.Note(Item),Item.Detail,
            $"容量 {Size}　{Display.SizeNote}"}
            .Where(s=>s.Length>0));
        public string PreviewDescription => Description+"\n"+RemovalAdvisory.Preview(source,Item);
        public bool Picked { get; set; }
        public string State { get; private set; }="尚未執行";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void SetStatus(string message)
        {
            State=message;
            PropertyChanged?.Invoke(this,new(nameof(State)));
        }
    }

    private readonly bool allowChanges;
    private readonly RemovalFlow flow;
    private readonly List<string> completed=[];
    private RemovalCatalog catalog=new([]);
    private Dictionary<RemovalItem,Row> rows=[];
    private Row[] plan=[];
    private CancellationTokenSource? running;
    private bool submitted;
    internal RemovalListCache? ListCache {get;init;}
    internal Exclusions? SizeExclusions {get;init;}
    internal Func<RemovalItem,Exclusions,CancellationToken,long?>? MeasureSize {get;init;}
    internal Action LaunchSettings {get;init;}=()=>
    {
        using var process=Process.Start(new ProcessStartInfo("ms-settings:appsfeatures"){UseShellExecute=true});
    };
    internal Action<Window,object> SaveReport {get;init;}=ArchiveWindow.SaveJson;
    internal IReadOnlyList<RemovalResidue> SelectedResidues { get; private set; }=[];
    internal RemovalResidue? SelectedResidue => SelectedResidues.Count==1 ? SelectedResidues[0] : null;
    internal IReadOnlyList<string> CompletedResults => completed;

    internal AdvancedAppsWindow(bool allowChanges) : this(allowChanges,RemovalFlow.Windows(),null)
    {
        ListCache=RemovalListCache.Shared;
    }

    internal AdvancedAppsWindow(bool allowChanges,RemovalFlow flow,RemovalCatalog? initial)
    {
        this.allowChanges=allowChanges;
        this.flow=flow;
        InitializeComponent();
        Viewport.Fit(this);
        Query.TextChanged+=(_,_)=>Filter();
        Sort.SelectionChanged+=(_,_)=>Filter();
        Consent.Checked+=(_,_)=>Accept.IsEnabled=Ready;
        Consent.Unchecked+=(_,_)=>Accept.IsEnabled=false;
        Residues.SelectionChanged+=(_,_)=>
        {
            var choices=Residues.SelectedItems.Cast<RemovalResidue>().ToArray();
            ReviewResidue.IsEnabled=allowChanges && OneVolume(choices);
            if (choices.Length!=0)
                Status.Text=ReviewResidue.IsEnabled ? $"已選取 {choices.Length} 個殘留資料夾，下一步會另行演練與確認。" :
                    "一次只能選擇同一磁碟的資料夾，請調整勾選項目。";
        };
        Closing+=(_,e)=>
        {
            if (running==null) return;
            e.Cancel=true;
            StopWaiting();
        };
        Settings.IsEnabled=allowChanges;
        if (initial==null) Loaded+=async (_,_)=>
        {
            if(ListCache?.Read() is { } previous && previous.Catalog.SizeScope==InstallationSizes.Scope(SizeExclusions))
                Display(previous.Catalog,previous.CapturedAt,true);
            else await RefreshAsync();
        };
        else Display(initial);
    }

    private bool Ready => allowChanges && !submitted && running==null && plan.Length!=0 &&
        ReviewPane.IsVisible && Consent.IsChecked==true;

    private void SetBusy(CancellationTokenSource? stop)
    {
        running=stop;
        bool busy=running!=null;
        Progress.Visibility=Cancel.Visibility=busy ? Visibility.Visible : Visibility.Collapsed;
        Done.Visibility=busy ? Visibility.Collapsed : Visibility.Visible;
        Cancel.IsEnabled=true;
        CatalogPane.IsEnabled=Scan.IsEnabled=Preview.IsEnabled=!busy;
        Settings.IsEnabled=!busy && allowChanges;
    }

    private async void Reload(object sender,RoutedEventArgs e) => await RefreshAsync();
    private void ExportAppsClick(object sender,RoutedEventArgs e)
    {
        if(ExportApps.IsEnabled && running==null && !submitted)
            SaveReport(this,CommandRouter.Envelope("uninstall",catalog));
    }

    private async Task RefreshAsync()
    {
        if (running!=null) return;
        ReturnToList();
        var scan=ListCache?.Invalidate();
        Display(null);
        using var stop=new CancellationTokenSource();
        SetBusy(stop);
        Status.Text="正在讀取 Windows 登錄、MSI 與本帳戶的 AppX 套件…";
        try
        {
            var inventory=await Task.Run(()=>flow.Read(true,stop.Token),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Status.Text="正在核對缺少估值或估值過大的安裝目錄，可停止等待…";
            var result=await Task.Run(()=>InstallationSizes.Apply(inventory,SizeExclusions,stop.Token,MeasureSize),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var entry=scan.HasValue ? ListCache!.Store(scan.Value,result) : null;
            Display(result,entry?.CapturedAt);
        }
        catch (OperationCanceledException) { Status.Text="已停止讀取，請重新掃描。"; }
        catch (Exception ex) { Status.Text=$"無法載入清單（{ex.GetType().Name}），請重新掃描。"; }
        finally { SetBusy(null); UpdateCount(); }
    }

    private void InvalidateList()
    {
        ListCache?.Invalidate();
        ExportApps.IsEnabled=false;
        ExportApps.ToolTip="請重新掃描後再匯出。";
        ListTime.Text="清單可能已過期，請重新掃描。";
        ListTime.Visibility=Visibility.Visible;
    }

    private void Display(RemovalCatalog? result,DateTimeOffset? time=null,bool cached=false)
    {
        ListTime.Visibility=time.HasValue ? Visibility.Visible : Visibility.Collapsed;
        ListTime.Text=time is { } whenRead ? (cached ? "快取" : "已掃描")+$" · {whenRead.LocalDateTime:yyyy/MM/dd HH:mm}"+
            (cached ? "　解除安裝前會重新核對。要匯出最新清單，請按「重新掃描」。" : "") : "";
        ExportApps.IsEnabled=result!=null && !cached;
        ExportApps.ToolTip=ExportApps.IsEnabled ? "另存本次完整清單 JSON，含篩選外的程式、路徑及讀取限制。" : "請先完成重新掃描。";
        catalog=result ?? new([]);
        rows=catalog.Items.Distinct().ToDictionary(item=>item,item=>new Row(item,catalog,flow.Pending.ContainsKey(item.Key)));
        Status.Text=(allowChanges ? "" : "目前僅供演練。")+
            (catalog.Errors>0 ? $"有 {catalog.Errors} 筆登錄讀取失敗，已停用桌面程式操作。" : "")+
            (catalog.AppxError==null ? "" : catalog.AppxError+"。")+
            "容量不代表可釋放空間。選取程式查看容量來源、限制與下一步。";
        Filter();
    }

    private void Filter()
    {
        Apps.ItemsSource=catalog.Search(Query.Text,Sort.SelectedIndex).Distinct().Select(item=>rows[item]).ToArray();
        Apps.SelectedIndex=Apps.Items.Count>0 ? 0 : -1;
        Details.Text=(Apps.SelectedItem as Row)?.Description ?? "找不到符合的項目。";
        UpdateCount();
    }

    private void UpdateCount()
    {
        int count=rows.Values.Count(row=>row.Picked);
        int hidden=count-Apps.Items.Cast<Row>().Count(row=>row.Picked);
        Counts.Text=$"顯示 {Apps.Items.Count:N0} / {rows.Count:N0}　已勾選 {count:N0}"+
            (hidden==0 ? "" : $"（含篩選外 {hidden}）");
        Preview.IsEnabled=running==null && count>0;
    }

    private void ShowDetails(object sender,SelectionChangedEventArgs e)
    {
        if (Apps.SelectedItem is Row row) Details.Text=row.Description;
    }

    private void PickVisible(object sender,RoutedEventArgs e)
    {
        foreach (var row in Apps.Items.Cast<Row>()) row.Picked=row.CanSelect;
        Apps.Items.Refresh();
        UpdateCount();
    }

    private void Clear(object sender,RoutedEventArgs e)
    {
        foreach (var row in rows.Values) row.Picked=false;
        Apps.Items.Refresh();
        UpdateCount();
    }

    private void Toggle(object sender,RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext:Row row }) Apps.SelectedItem=row;
        UpdateCount();
    }

    private void Review(object sender,RoutedEventArgs e)
    {
        if (running!=null || submitted) return;
        plan=rows.Values.Where(x=>x.Picked && x.CanSelect && catalog.Current(x.Item)).ToArray();
        if (plan.Length==0) return;
        Settings.IsEnabled=false;
        Plan.ItemsSource=plan;
        CatalogPane.Visibility=Scan.Visibility=Preview.Visibility=Visibility.Collapsed;
        ExportApps.Visibility=Visibility.Collapsed;
        ReviewPane.Visibility=Back.Visibility=Visibility.Visible;
        TitleText.Text="解除安裝演練";
        Counts.Text=$"共 {plan.Length:N0} 個程式，含篩選外的勾選";
        Warning.Text="解除安裝可能一併移除使用者資料、影響其他帳戶或需要重新啟動。請先儲存工作並關閉相關程式。"+
            "各項會依序處理，停止等待不會終止已啟動的程式。殘留資料夾需另行檢視與確認。";
        if (plan.Any(row=>row.Item.Type=="Steam"))
            Warning.Text+="Steam 遊戲需在用戶端確認，最多等候 10 分鐘。LocalSweep 不處理遊戲資料夾。";
        Consent.IsChecked=false;
        Consent.Visibility=Accept.Visibility=allowChanges ? Visibility.Visible : Visibility.Collapsed;
        Status.Text=allowChanges ? "目前為演練，尚未送出。請核對完整清單再勾選同意。" : "目前僅供演練，無法執行解除安裝。";
        Back.Focus();
    }

    private void ReturnToList()
    {
        submitted=false;
        plan=[];
        Settings.IsEnabled=allowChanges;
        Plan.ItemsSource=null;
        Residues.ItemsSource=null;
        Consent.IsChecked=false;
        ReviewPane.Visibility=Back.Visibility=Accept.Visibility=ResiduePane.Visibility=Visibility.Collapsed;
        CatalogPane.Visibility=Scan.Visibility=Preview.Visibility=Visibility.Visible;
        ExportApps.Visibility=Visibility.Visible;
        TitleText.Text="批次解除安裝";
        UpdateCount();
    }

    private void LeavePreview(object sender,RoutedEventArgs e)
    {
        if (running!=null || submitted) return;
        ReturnToList();
        Status.Text="演練已結束，未送出解除安裝。";
    }

    private async void Execute(object sender,RoutedEventArgs e)
    {
        if (!Ready) return;
        submitted=true;
        InvalidateList();
        using var stop=new CancellationTokenSource();
        SetBusy(stop);
        Back.Visibility=Accept.Visibility=Consent.Visibility=Visibility.Collapsed;
        TitleText.Text="正在解除安裝";
        var leftovers=new List<RemovalResidue>();
        int done=0,attempted=0;
        try
        {
            foreach (var row in plan)
            {
                if (stop.IsCancellationRequested) break;
                attempted++;
                Status.Text=$"正在處理第 {attempted} / {plan.Length} 項，請留意 Windows 或原廠程式的提示。";
                Plan.ScrollIntoView(row);
                row.SetStatus(row.Item.Type=="Steam" ? "請留意 Steam 確認視窗。等待遊戲登錄移除，最多 10 分鐘…" :
                    "核對身分、等待結束與回讀…");
                int step=attempted;
                void ProgressChanged(string message)=>Dispatcher.InvokeAsync(()=>
                {
                    if(running==stop && !stop.IsCancellationRequested && attempted==step)
                    {
                        row.SetStatus(message);
                        Status.Text=$"第 {step} / {plan.Length} 項　"+message;
                    }
                });
                var execution=flow with {InstallerProgress=ProgressChanged};
                var outcome=await Task.Run(()=>execution.RunAsync(catalog,row.Item,true,stop.Token));
                row.SetStatus(outcome.Message);
                if (!outcome.Removed) break;
                done++;
                if (outcome.Residue!=null) leftovers.Add(outcome.Residue);
            }
        }
        finally
        {
            foreach (var row in plan)
                completed.Add($"{row.Item.Type} · {row.Item.Name} · {row.Item.Version} · {row.Item.Id} · {row.State}");
            SetBusy(null);
            TitleText.Text="解除安裝結果";
            Counts.Text=$"已確認移除 {done} / {plan.Length} 個";
            Warning.Text="請核對各項結果。狀態不明時請先到 Windows 設定確認，避免重複送出。";
            Status.Text=$"未確認完成 {attempted-done} 個，未執行 {plan.Length-attempted} 個。"+
                (leftovers.Count==0 ? "" : "重新掃描或關閉會結束本批殘留檢視。");
            Scan.Visibility=Visibility.Visible;
            Residues.ItemsSource=leftovers;
            ResiduePane.Visibility=leftovers.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void StopWaiting()
    {
        if (running==null) return;
        running.Cancel();
        Cancel.IsEnabled=false;
        Status.Text="正在停止等待，已送出的操作可能仍在執行。";
    }

    private void Stop(object sender,RoutedEventArgs e) => StopWaiting();
    private void Finish(object sender,RoutedEventArgs e) => Close();

    internal static bool OneVolume(RemovalResidue[] choices) =>
        choices.Length>0 && choices.All(choice=>Path.IsPathFullyQualified(choice.Path)) &&
        choices.Select(choice=>Path.GetPathRoot(choice.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1;

    private void SelectResidue(object sender,RoutedEventArgs e)
    {
        var choices=Residues.SelectedItems.Cast<RemovalResidue>().ToArray();
        if (!allowChanges || running!=null || !submitted || !OneVolume(choices)) return;
        SelectedResidues=choices;
        DialogResult=true;
    }

    private void OpenSettings(object sender,RoutedEventArgs e)
    {
        if (!Settings.IsEnabled || !allowChanges || running!=null) return;
        InvalidateList();
        try
        {
            LaunchSettings();
            Status.Text="已要求開啟 Windows 設定，沒有送出解除安裝。返回後請重新掃描。";
        }
        catch (Exception ex) { Status.Text=$"無法開啟設定（{ex.GetType().Name}），請手動前往 Windows 的已安裝應用程式。"; }
    }
}
