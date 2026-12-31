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
    private CancellationTokenSource? running;
    private bool closed,loading;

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
    private void SelectionChanged(object sender,SelectionChangedEventArgs e) => ShowSelection();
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
        Refresh.IsEnabled=Tasks.IsEnabled=Execute.IsEnabled=false;
        var previous=(Tasks.SelectedItem as MaintenanceItem)?.Id;
        State.Text="正在讀取權限及磁碟資料…";
        try
        {
            var data=await Task.Run(read);
            if (closed) return;
            preview=data;
            Summary.Text=allowChanges ? "選一項查看影響。進階工作可在這裡單獨授權。" : "唯讀模式僅提供目前權限可用的診斷。";
            Conditions.Text=(allowChanges ? "標準模式" : "唯讀模式")+"   ·   "+
                (data.Administrator ? "系統管理員" : "一般權限")+"   ·   "+
                (data.ExternalPower switch { true=>"外接電源",false=>"電池供電",_=>"電源不明" })+
                $"   ·   已開機 {TimeSpan.FromSeconds(data.UptimeSeconds).TotalDays:N1} 天";
            static string Size(long? amount) => amount.HasValue ? $"{amount/1073741824d:N1} GiB" : "—";
            var drive=data.Drives.FirstOrDefault(d=>d.System);
            Health.Text=$"可用記憶體 {Size(data.AvailableMemoryBytes)} / {Size(data.TotalMemoryBytes)}    ·    "+
                $"系統磁碟可用 {Size(drive?.FreeBytes)} / {Size(drive?.TotalBytes)}"+
                (data.Warnings.Length==0 ? "" : "   ·   部分磁碟無法讀取");
            var view=new ListCollectionView(data.Items.ToList());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MaintenanceItem.Section)));
            Tasks.ItemsSource=view;
            Tasks.SelectedItem=data.Items.FirstOrDefault(i=>i.Id==previous) ?? data.Items.FirstOrDefault();
            Tasks.ScrollIntoView(Tasks.SelectedItem);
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
            Refresh.IsEnabled=Tasks.IsEnabled=true;
            ShowSelection();
        }
    }

    private string? Blocked(MaintenanceItem item) => preview==null ? "尚未讀取環境。" :
        MaintenanceService.WindowRestriction(item,allowChanges,preview);

    private void ShowSelection()
    {
        if (running!=null || loading || closed) return;
        Storage.Visibility=allowChanges && Tasks.SelectedItem is MaintenanceItem {Id:"delivery"} ?
            Visibility.Visible : Visibility.Collapsed;
        if (Tasks.SelectedItem is not MaintenanceItem item)
        {
            Execute.IsEnabled=false;
            State.Text="請先選取工作。";
            return;
        }
        Heading.Text=item.Name;
        Details.ScrollToHome();
        Impact.Text=item.Impact;
        Operation.Text=item.Operation;
        var block=Blocked(item);
        bool elevate=block==null && item.Admin && preview?.Administrator==false;
        Shield.Visibility=elevate ? Visibility.Visible : Visibility.Collapsed;
        ActionLabel.Text=elevate ? "以管理員身分"+(item.Changes ? "執行…" : "診斷…") :
            item.Changes ? "確認變更…" : "開始診斷…";
        AutomationProperties.SetName(Execute,ActionLabel.Text+" "+item.Name);
        Restriction.Text=block ?? (item.Changes ? "此操作無法在這裡復原。停止等待不會中斷系統工作。" : "只檢查狀態，不會變更系統。");
        Execute.IsEnabled=block==null;
        State.Text=block ?? (elevate ? (item.NeedsPower ? "需外接電源及健康磁碟。": "")+
            "Windows 將要求管理員權限。授權只適用於這一項，確認後才執行。" : item.Requirements);
    }

    internal static string Confirmation(MaintenanceItem item) =>
        item.Name+"\n"+item.Requirements+"\n\n"+item.Impact+"\n"+item.Operation+"\n\n"+
        (item.Changes ? "操作無法在這裡復原。停止等待不會撤回變更。\n" : "")+"要執行這一項工作嗎？";

    private async void RunClick(object sender,RoutedEventArgs e)
    {
        if (running!=null || loading || Tasks.SelectedItem is not MaintenanceItem item || Blocked(item)!=null) return;
        bool elevate=item.Admin && preview?.Administrator==false;
        if (!elevate && MessageBox.Show(this,Confirmation(item),"確認系統維護",MessageBoxButton.YesNo,
            item.Changes ? MessageBoxImage.Warning : MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
        {
            State.Text="已取消確認，沒有執行。";
            return;
        }
        using var source=new CancellationTokenSource();
        running=source;
        Storage.Visibility=Visibility.Collapsed;
        Execute.IsEnabled=Refresh.IsEnabled=Tasks.IsEnabled=false;
        Cancel.Visibility=Visibility.Visible;
        Cancel.IsEnabled=true;
        Cancel.Content=elevate || item.Changes ? "停止等待" : "取消診斷";
        State.Text=(elevate ? "等候 Windows 授權與執行結果 · " : "執行中 · ")+item.Name;
        try
        {
            var result=elevate ? await request(item,allowChanges,source.Token) :
                await MaintenanceService.RunSelectedAsync(item.Id,item.Volume,allowChanges,true,source.Token);
            results.Add(result);
            var label=result.State switch
            {
                "Completed"=>"已完成","Blocked"=>"未執行","Failed"=>"失敗","Cancelled"=>"已取消",_=>"結果不明"
            };
            string text=$"{DateTime.Now:HH:mm:ss}  {item.Name} · {label}\n{result.Detail}";
            History.Text=text+(results.Count>1 ? "\n\n"+History.Text : "");
            History.ScrollToHome();
        }
        finally
        {
            running=null;
            Cancel.Visibility=Visibility.Collapsed;
            Refresh.IsEnabled=Tasks.IsEnabled=true;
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
