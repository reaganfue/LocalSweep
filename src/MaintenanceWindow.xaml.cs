using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Automation;

namespace LocalSweep;

public partial class MaintenanceWindow : Window
{
    private readonly bool allowChanges;
    private readonly Func<MaintenancePreview> read;
    private readonly Func<MaintenanceItem,bool,CancellationToken,Task<MaintenanceResult>> request;
    private readonly List<MaintenanceResult> results=new();
    internal IReadOnlyList<MaintenanceResult> CompletedResults => results.AsReadOnly();
    private MaintenancePreview? preview;
    private MaintenancePreview? report;
    internal Action<Window,object> SaveReport {get;init;}=ArchiveWindow.SaveJson;
    private CancellationTokenSource? running;
    private bool closed,loading;
    private bool caches;
    private DiagnosisReport? diagnosis;
    internal Func<string,CancellationToken,Task<MaintenanceResult>>? DiagnosticRead {get;init;}
    // WPF tracks selected records by hash. Keep mutable checks out of the record.
    private readonly HashSet<string> checkedIds=new(StringComparer.Ordinal);
    internal Exclusions? CacheExclusions { get; init; }
    internal Func<string,bool>? ConfirmBatch { get; init; }

    public MaintenanceWindow(bool allowChanges) :
        this(allowChanges,MaintenanceService.WindowPreview,MaintenanceService.RunElevatedAsync) { }

    internal MaintenanceWindow(bool allowChanges,Func<MaintenancePreview> read,
        Func<MaintenanceItem,bool,CancellationToken,Task<MaintenanceResult>> request)
    {
        this.allowChanges=allowChanges;
        this.read=read;
        this.request=request;
        InitializeComponent();
        Viewport.Fit(this);
        Loaded+=(_,_)=>Reload();
        Closing+=BeforeClose;
        Closed+=(_,_)=>closed=true;
    }

    private void RefreshClick(object sender,RoutedEventArgs e) => Reload();
    private void ExportOptimizeClick(object sender,RoutedEventArgs e)
    {
        if(!caches && !loading && running==null && report!=null)
            SaveReport(this,CommandRouter.Envelope("optimize",report));
    }
    private void CacheModeClick(object sender,RoutedEventArgs e)
    {
        if (running!=null || loading) return;
        caches=!caches;
        CacheOptions.Content=caches ? "返回系統維護" : "進階快取";
        Reload();
    }
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)=>BackToTasksClick(sender,e);
    private void BackToTasksClick(object sender,RoutedEventArgs e)
    {
        if(running!=null || loading || closed) return;
        HideDiagnosis();
        ShowSelection();
    }

    private void HideDiagnosis()
    {
        diagnosis=null;
        DiagnosisPanel.Visibility=Visibility.Collapsed;
        TaskDetails.Visibility=Visibility.Visible;
    }

    private void ExportDiagnosisClick(object sender,RoutedEventArgs e)
    {
        if(running==null && !loading && diagnosis!=null)
            SaveReport(this,CommandRouter.Envelope("optimize",diagnosis));
    }

    private async void DiagnoseClick(object sender,RoutedEventArgs e)
    {
        if(caches || running!=null || loading || closed || preview==null) return;
        using var stop=new CancellationTokenSource();
        running=stop;
        HideDiagnosis();
        Tasks.IsEnabled=Refresh.IsEnabled=CacheOptions.IsEnabled=ExportOptimize.IsEnabled=Diagnose.IsEnabled=false;
        RunBatch.Visibility=Execute.Visibility=Storage.Visibility=Visibility.Collapsed;
        Cancel.Visibility=Visibility.Visible;
        Cancel.Content="取消診斷";
        Cancel.IsEnabled=true;
        try
        {
            var summary=await MaintenanceDiagnosis.RunAsync(stop.Token,DiagnosticRead,status=>State.Text=status);
            if(closed) return;
            diagnosis=summary;
            foreach(var item in summary.Checks.Where(x=>x.State!="Skipped"))
                results.Add(new(item.Id,item.State,null,item.Detail));
            string detail=string.Join("\n\n",summary.Checks.Select(item=>
                item.Name+"　·　"+MaintenanceDiagnosis.Label(item)+"\n"+item.Detail));
            DiagnosisSummary.Text=summary.Summary;
            DiagnosisSummary.Foreground=summary.Attention>0 || summary.Incomplete>0 ?
                System.Windows.Media.Brushes.SaddleBrown : System.Windows.Media.Brushes.DarkSlateGray;
            DiagnosisText.Text=detail;
            DiagnosisText.ScrollToHome();
            History.Text=$"{summary.CheckedAt:HH:mm:ss}  一鍵診斷 · {summary.Summary}\n{detail}"+
                (History.Text.StartsWith("尚未執行") ? "" : "\n\n"+History.Text);
            History.ScrollToHome();
            TaskDetails.Visibility=Visibility.Collapsed;
            DiagnosisPanel.Visibility=Visibility.Visible;
            State.Text="僅執行唯讀診斷，未變更系統。"+(checkedIds.Count>0 ? "原勾選項目未執行。" : "");
        }
        finally
        {
            running=null;
            Cancel.Visibility=Visibility.Collapsed;
            Tasks.IsEnabled=Refresh.IsEnabled=CacheOptions.IsEnabled=Diagnose.IsEnabled=true;
            ExportOptimize.IsEnabled=report!=null;
            if(diagnosis==null) ShowSelection();
        }
    }
    private void CloseClick(object sender,RoutedEventArgs e) => Close();
    private void StorageClick(object sender,RoutedEventArgs e)
    {
        if(!allowChanges || running!=null || loading || Tasks.SelectedItem is not MaintenanceItem {Id:"delivery"}) return;
        if(MessageBox.Show(this,"只開啟 Windows 儲存空間，沒有自動清理。Windows 不會套用 LocalSweep 的排除清單，請逐項核對。要繼續嗎？",
            "前往 Windows",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try
        {
            using var window=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:storagesense"){UseShellExecute=true});
            State.Text="已請 Windows 開啟儲存空間，未執行清理。";
        }
        catch(Exception) { State.Text="無法開啟。請從 Windows 設定的系統頁面檢查儲存空間。"; }
    }
    private void CancelClick(object sender,RoutedEventArgs e) => StopWaiting();

    private async void Reload()
    {
        if (loading || running!=null) return;
        loading=true;
        HideDiagnosis();
        preview=null;
        Diagnose.IsEnabled=false;
        Diagnose.Visibility=caches ? Visibility.Collapsed : Visibility.Visible;
        report=null;
        ExportOptimize.IsEnabled=false;
        ExportOptimize.Visibility=caches ? Visibility.Collapsed : Visibility.Visible;
        ExportOptimize.ToolTip="請等候環境讀取完成。";
        checkedIds.Clear();
        CacheOptions.IsEnabled=Refresh.IsEnabled=Tasks.IsEnabled=Execute.IsEnabled=RunBatch.IsEnabled=false;
        var previous=(Tasks.SelectedItem as MaintenanceItem)?.Id;
        State.Text="正在讀取權限及磁碟資料…";
        try
        {
            var data=await Task.Run(read);
            if (closed) return;
            preview=data;
            Summary.Text=caches ? "僅限單項。快取不會移至資源回收筒，每次清除都需要確認。" :
                "一鍵檢查磁碟、啟動項和離線更新，不會變更系統。";
            Conditions.Text=(allowChanges ? "標準模式" : "唯讀模式")+"   ·   "+
                (data.Administrator ? "系統管理員" : "一般權限")+"   ·   "+
                (data.ExternalPower switch { true=>"外接電源",false=>"電池供電",_=>"電源不明" })+
                $"   ·   已開機 {TimeSpan.FromSeconds(data.UptimeSeconds).TotalDays:N1} 天";
            static string Size(long? amount) => amount.HasValue ? $"{amount/1073741824d:N1} GiB" : "—";
            var drive=data.Drives.FirstOrDefault(d=>d.System);
            Health.Text=$"可用記憶體 {Size(data.AvailableMemoryBytes)} / {Size(data.TotalMemoryBytes)}    ·    "+
                $"系統磁碟可用 {Size(drive?.FreeBytes)} / {Size(drive?.TotalBytes)}"+
                (data.Warnings.Length==0 ? "" : "   ·   部分磁碟無法讀取");
            var items=caches ? OwnerCache.Choices() : data.Items.ToArray();
            var view=new ListCollectionView(items.ToList());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MaintenanceItem.Section)));
            Tasks.UnselectAll();
            Tasks.ItemsSource=view;
            if(!caches) Tasks.SelectedItem=items.FirstOrDefault(i=>i.Id==previous) ?? items.FirstOrDefault();
            if(Tasks.SelectedItem!=null) Tasks.ScrollIntoView(Tasks.SelectedItem);
            if(!caches) report=MaintenanceService.Report(data);
        }
        catch (Exception ex)
        {
            preview=null;
            Tasks.ItemsSource=null;
            Summary.Text=$"無法讀取環境（{ex.GetType().Name}），請重新整理。";
            Conditions.Text=Health.Text=Impact.Text=Operation.Text=Restriction.Text="";
            Heading.Text="預覽無法使用";
        }
        finally
        {
            loading=false;
            Diagnose.IsEnabled=report!=null;
            ExportOptimize.IsEnabled=report!=null;
            ExportOptimize.ToolTip=report==null ? "請重新整理以取得可用的維護計畫。" :
                "另存此次環境與計畫。依目前權限列出限制，視窗可另外要求單項授權。不含進階快取與執行結果。";
            CacheOptions.IsEnabled=Refresh.IsEnabled=Tasks.IsEnabled=true;
            ShowSelection();
        }
    }

    private string? Blocked(MaintenanceItem item) => preview==null ? "尚未讀取環境。" :
        MaintenanceService.WindowRestriction(item,allowChanges,preview) ??
        (OwnerCache.IsOwner(item.Id) ? OwnerCache.Restriction(item.Id,CacheExclusions,preview.Administrator) : null);

    private MaintenanceItem[] CheckedTasks()=> Tasks.Items.Cast<MaintenanceItem>()
        .Where(i=>checkedIds.Contains(i.Id) && i.CanBatch).ToArray();

    private void BatchCheckLoaded(object sender,RoutedEventArgs e)
    {
        if(sender is CheckBox {DataContext:MaintenanceItem item} box)
            box.IsChecked=checkedIds.Contains(item.Id);
    }

    private void BatchSelection(object sender,RoutedEventArgs e)
    {
        if(sender is CheckBox {DataContext:MaintenanceItem item} box && item.CanBatch && !caches && !loading && running==null)
        {
            HideDiagnosis();
            if(box.IsChecked==true) checkedIds.Add(item.Id);
            else checkedIds.Remove(item.Id);
            Tasks.SelectedItem=item;
            ShowSelection();
        }
    }

    private void ShowSelection()
    {
        if (running!=null || loading || closed) return;
        var batch=CheckedTasks();
        RunBatch.Visibility=batch.Length!=0 ? Visibility.Visible : Visibility.Collapsed;
        RunBatch.Content=$"依序執行 {batch.Length} 項…";
        RunBatch.IsEnabled=batch.Length!=0 && batch.All(i=>Blocked(i)==null);
        Execute.Visibility=batch.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        Storage.Visibility=allowChanges && Tasks.SelectedItem is MaintenanceItem {Id:"delivery"} ?
            Visibility.Visible : Visibility.Collapsed;
        if (Tasks.SelectedIndex<0 || Tasks.SelectedItem is not MaintenanceItem item || !Tasks.Items.Contains(item))
        {
            Execute.IsEnabled=false;
            Heading.Text=caches ? "選擇要管理的快取" : "工作預覽";
            Impact.Text=caches ? "由原工具或 Windows 服務清除，無法復原。這裡的工作不會加入批次。" : "";
            Operation.Text=Restriction.Text="";
            Shield.Visibility=Visibility.Collapsed;
            ActionLabel.Text=caches ? "核對快取…" : "開始診斷…";
            State.Text="請先選取一項工作。";
            return;
        }
        Heading.Text=item.Name;
        Details.ScrollToHome();
        Impact.Text=item.Impact;
        Operation.Text=item.Operation;
        var block=Blocked(item);
        bool elevate=block==null && item.Admin && preview?.Administrator==false;
        Shield.Visibility=elevate ? Visibility.Visible : Visibility.Collapsed;
        ActionLabel.Text=caches ? (elevate ? "授權並核對快取…" : "核對快取…") :
            elevate ? "以管理員身分"+(item.Changes ? "執行…" : "診斷…") :
            item.Changes ? "確認變更…" : "開始診斷…";
        AutomationProperties.SetName(Execute,ActionLabel.Text+" "+item.Name);
        Restriction.Text=block ?? (item.Changes ? "此操作無法在這裡復原。停止等待不會中斷系統工作。" : "只檢查狀態，不會變更系統。");
        Execute.IsEnabled=block==null;
        State.Text=block ?? (elevate ? (item.NeedsPower ? "需外接電源及健康磁碟。": "")+
            "Windows 將要求管理員權限。授權只適用於這一項，確認後才執行。" : item.Requirements);
        if(batch.Length>0)
        {
            var denied=batch.FirstOrDefault(i=>Blocked(i)!=null);
            State.Text=denied==null ? $"已勾選 {batch.Length} 項，取消勾選可回到單項。執行中斷即停止後續工作。" :
                denied.Name+"："+Blocked(denied);
        }
    }

    internal static string Confirmation(MaintenanceItem item) =>
        item.Name+"\n"+item.Requirements+"\n\n"+item.Impact+"\n"+item.Operation+"\n\n"+
        (item.Changes ? "操作無法在這裡復原。停止等待不會撤回變更。\n" : "")+"要執行這一項工作嗎？";

    private async void RunClick(object sender,RoutedEventArgs e)
    {
        if (diagnosis!=null || running!=null || loading || CheckedTasks().Length>0 || Tasks.SelectedIndex<0 ||
            Tasks.SelectedItem is not MaintenanceItem item || !Tasks.Items.Contains(item) ||
            caches!=OwnerCache.IsOwner(item.Id) || Blocked(item)!=null) return;
        bool elevate=item.Admin && preview?.Administrator==false;
        if (!caches && !elevate && MessageBox.Show(this,Confirmation(item),"確認系統維護",MessageBoxButton.YesNo,
            item.Changes ? MessageBoxImage.Warning : MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
        {
            State.Text="已取消確認，沒有執行。";
            return;
        }
        await RunWork([item],false);
    }

    private async void BatchClick(object sender,RoutedEventArgs e)
    {
        if (diagnosis!=null || running!=null || loading || caches) return;
        var batch=CheckedTasks();
        if(batch.Length==0 || batch.Any(i=>Blocked(i)!=null)) return;
        string message=string.Join("\n\n",batch.Select(i=>i.Name+" · "+i.Requirements+"\n"+i.Impact))+
            "\n\n依此順序執行。系統變更無法復原，停止不會撤回已送出的工作。";
        bool confirmed=ConfirmBatch?.Invoke(message) ?? (MessageBox.Show(this,message,"確認執行勾選項目",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes);
        if(!confirmed) { State.Text="已取消確認，沒有執行。"; return; }
        await RunWork(batch,true);
    }

    private async Task RunWork(MaintenanceItem[] plan,bool batch)
    {
        using var source=new CancellationTokenSource();
        running=source;
        Storage.Visibility=Visibility.Collapsed;
        RunBatch.Visibility=Visibility.Collapsed;
        Diagnose.IsEnabled=ExportOptimize.IsEnabled=Execute.IsEnabled=CacheOptions.IsEnabled=Refresh.IsEnabled=Tasks.IsEnabled=false;
        Cancel.Visibility=Visibility.Visible;
        Cancel.IsEnabled=true;
        Cancel.Content=batch ? "停止批次" : plan[0].Admin || plan[0].Changes ? "停止等待" : "取消診斷";
        int index=0;
        async Task<MaintenanceResult> Send(MaintenanceItem item,CancellationToken token)
        {
            if(Blocked(item) is {} block) return new(item.Id,"Blocked",null,block);
            bool elevate=item.Admin && preview?.Administrator==false;
            State.Text=$"{++index} / {plan.Length}　"+(elevate ? "等候 Windows 授權 · " : "執行中 · ")+item.Name;
            if(elevate) return await request(item,allowChanges,token);
            if(OwnerCache.IsOwner(item.Id))
                return await MaintenanceService.RunCacheAsync(item.Id,CacheExclusions,allowChanges,
                    prompt=>MessageBox.Show(this,Confirmation(prompt),"確認永久清除快取",
                        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes,token);
            return await MaintenanceService.RunSelectedAsync(item.Id,item.Volume,allowChanges,true,token);
        }
        void Record(MaintenanceItem item,MaintenanceResult result)
        {
            results.Add(result);
            var label=result.State switch
            {
                "Completed"=>"已完成","Blocked"=>"未執行","Failed"=>"失敗","Cancelled"=>"已取消",_=>"結果不明"
            };
            string text=$"{DateTime.Now:HH:mm:ss}  {item.Name} · {label}\n{result.Detail}";
            History.Text=text+(results.Count>1 ? "\n\n"+History.Text : "");
            History.ScrollToHome();
        }
        try
        {
            if(batch) await MaintenanceBatch.RunAsync(plan,Send,Record,source.Token);
            else Record(plan[0],await Send(plan[0],source.Token));
        }
        finally
        {
            running=null;
            Diagnose.IsEnabled=ExportOptimize.IsEnabled=report!=null;
            Cancel.Visibility=Visibility.Collapsed;
            CacheOptions.IsEnabled=Refresh.IsEnabled=Tasks.IsEnabled=true;
            if(batch)
            {
                checkedIds.Clear();
                Tasks.Items.Refresh();
            }
            ShowSelection();
        }
    }

    private void StopWaiting()
    {
        if (running==null) return;
        running.Cancel();
        Cancel.IsEnabled=false;
        State.Text="正在核對送出狀態，請稍候。";
    }

    private void BeforeClose(object? sender,CancelEventArgs e)
    {
        if (running==null) return;
        e.Cancel=true;
        if (!running.IsCancellationRequested && MessageBox.Show(this,
            "仍在執行。停止等待不會撤回已送出的變更。要停止等待並查看目前結果嗎？",
            "確認停止",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            StopWaiting();
    }
}
