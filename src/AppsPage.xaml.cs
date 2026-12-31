using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LocalSweep;

public partial class AppsPage : UserControl
{
    private AppServices? services;
    private CancellationTokenSource? running;
    private AppInventory inventory=new([]);
    private AppCaches caches=new([]);
    private bool showCaches,needsRefresh;
    private AppEntry? confirming,pending;

    internal event Action<string>? PreviewRequested;
    internal bool IsWorking => running!=null;
    internal bool UninstallPending {get;private set;}
    internal void EnableWindows() => Configure(AppsWindows.Services());
    internal void Configure(AppServices source) => services=source;

    public AppsPage()
    {
        InitializeComponent();
        InstalledTab.Click+=(_,_)=>LoadList(false);
        CacheTab.Click+=(_,_)=>LoadList(true);
        Refresh.Click+=(_,_)=>LoadList(showCaches);
        Search.TextChanged+=(_,_)=>Filter();
        Sort.SelectionChanged+=(_,_)=>Filter();
        InstalledList.SelectionChanged+=(_,_)=>Describe();
        CacheList.SelectionChanged+=(_,_)=>Describe();
        Proceed.Click+=(_,_)=>StartAction();
        Dismiss.Click+=(_,_)=>CloseConfirmation();
        Confirm.Click+=(_,_)=>Handoff();
        Abort.Click+=(_,_)=>running?.Cancel();
        PreviewKeyDown+=(_,e)=>
        {
            if (e.Key==Key.Escape && confirming!=null) { e.Handled=true; CloseConfirmation(); }
        };
    }

    internal void Activate() => LoadList(showCaches);

    internal void Stop()
    {
        running?.Cancel();
        running=null;
        confirming=null;
        Confirmation.Visibility=Busy.Visibility=Visibility.Collapsed;
        Workspace.IsEnabled=true;
    }

    private void Report(string text)
    {
        Notice.Text=text;
        Notice.Visibility=text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void LoadList(bool residues)
    {
        if (IsWorking || confirming!=null) return;
        showCaches=residues;
        InstalledTab.Tag=residues ? null : "active";
        CacheTab.Tag=residues ? "active" : null;
        InstalledList.Visibility=Filters.Visibility=residues ? Visibility.Collapsed : Visibility.Visible;
        CacheList.Visibility=CacheIntro.Visibility=residues ? Visibility.Visible : Visibility.Collapsed;
        ProductHeader.Text=residues ? "疑似殘留快取" : "應用程式與發行者";
        VersionHeader.Text=residues ? "辨識檔案" : "版本與安裝日期";
        SizeHeader.Text=residues ? "快取大小" : "估計大小";
        Proceed.Content=residues ? "前往清理預覽" : "解除安裝…";
        inventory=new([]);
        caches=new([]);
        needsRefresh=true;
        CacheList.ItemsSource=null;
        Filter();
        if (services is not { } source)
        {
            Report("此工作階段未連接應用程式清單。");
            return;
        }

        await Run(residues ? "正在核對安裝記錄與快取…" : "正在讀取安裝記錄…",token=>
        {
            var current=source.Read(token);
            return (current,found:residues ? AppCaches.Scan(source.Roots,current,token) : new AppCaches([]));
        },result=>
        {
            inventory=result.current;
            caches=result.found;
            needsRefresh=false;
            var notices=new List<string>();
            if (inventory.Errors!=0)
                notices.Add($"有 {inventory.Errors} 處安裝記錄讀取失敗，清單不完整。"+
                    (residues ? "已暫停辨識殘留。" : "解除安裝僅開啟系統設定。"));
            if (caches.Errors!=0) notices.Add($"有 {caches.Errors} 處快取無法讀取，結果不完整。");
            if (pending!=null)
            {
                var state=inventory.Presence(pending);
                notices.Add(state switch
                {
                    AppPresence.Present=>"上次選擇的程式仍在清單中。請確認 Windows 的處理結果。",
                    AppPresence.Missing=>"已找不到上次選擇的安裝記錄。可在「疑似殘留」檢查快取。",
                    _=>"無法確認上次選擇的程式是否已移除，請在 Windows 設定中核對。"
                });
                if (state==AppPresence.Missing) pending=null;
            }
            Report(string.Join(" ",notices));
            CacheList.ItemsSource=caches.Items;
            Filter();
        });
    }

    private void Filter()
    {
        Placeholder.Visibility=Search.Text.Length>0 ? Visibility.Collapsed : Visibility.Visible;
        var apps=inventory.Search(Search.Text,(AppOrder)Sort.SelectedIndex);
        InstalledList.SelectedItem=null;
        InstalledList.ItemsSource=apps;
        int count=showCaches ? caches.Items.Length : apps.Length;
        CountLabel.Text=needsRefresh ? "等待重新整理" : showCaches ? $"{count:N0} 個快取位置" :
            $"顯示 {count:N0} / {inventory.Items.Count(item=>item.Visible):N0} 項";
        Empty.Visibility=count==0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text=needsRefresh ? "請重新整理清單。" : showCaches ?
            (inventory.Errors>0 ? "讀取完整清單後才能辨識殘留。" : "在可讀取的位置未發現疑似殘留。") :
            (string.IsNullOrWhiteSpace(Search.Text) ? "沒有可顯示的安裝記錄。" : "找不到符合的應用程式，請調整搜尋內容。");
        Describe();
    }

    private void Describe()
    {
        var app=InstalledList.SelectedItem as AppEntry;
        var cache=CacheList.SelectedItem as AppCache;
        Selection.Text=showCaches ? cache?.Name ?? "選取一個快取位置" : app?.Name ?? "選取一個應用程式";
        Selection.ToolTip=showCaches ? cache?.Path : app?.Details;
        var reason=needsRefresh ? "請重新整理後再操作。" :
            showCaches && PreviewRequested==null ? "此工作階段未連接清理預覽。" :
            showCaches && cache==null ? "選取快取後可查看候選檔案，設定與使用者資料會保留。" :
            !showCaches && app==null ? "清單來自 Windows 解除安裝登錄，可能不含商店或可攜版程式。" : "";
        Proceed.IsEnabled=reason.Length==0;
        Hint.Text=reason.Length!=0 ? reason : showCaches ?
            "只掃描所選快取。預覽會另查保留天數、使用狀態與排除項目。" :
            $"{app!.PublisherLabel} · {app.Source}。下一步會先請你確認。";
        Hint.TextTrimming=TextTrimming.CharacterEllipsis;
        Hint.MaxHeight=40;
        Proceed.ToolTip=Hint.Text;
    }

    private async void StartAction()
    {
        if (IsWorking || needsRefresh || confirming!=null || services is not { } source) return;
        if (showCaches)
        {
            if (CacheList.SelectedItem is not AppCache cache || !caches.Items.Contains(cache)) return;
            await Run("正在重新核對快取位置…",token=>
                AppCaches.CanPreview(cache.Path,source.Roots,source.Read(token),token),valid=>
            {
                if (valid) PreviewRequested?.Invoke(cache.Path);
                else
                {
                    needsRefresh=true;
                    Report("安裝狀態或快取位置已變動，或資料不完整。請重新整理再試。");
                    Describe();
                }
            });
            return;
        }
        if (InstalledList.SelectedItem is not AppEntry selected || !inventory.ContainsExactly(selected)) return;
        confirming=selected;
        Identity.Text=selected.Details;
        Workspace.IsEnabled=false;
        Confirmation.Visibility=Visibility.Visible;
        Dismiss.Focus();
    }

    private void CloseConfirmation()
    {
        confirming=null;
        Confirmation.Visibility=Visibility.Collapsed;
        Workspace.IsEnabled=true;
        Proceed.Focus();
    }

    private async void Handoff()
    {
        if (!Confirm.IsEnabled || UninstallPending || confirming is not { } selected || IsWorking || services is not { } source) return;
        CloseConfirmation();
        if (!ReferenceEquals(selected,InstalledList.SelectedItem) || needsRefresh || showCaches) return;
        var original=inventory;
        pending=selected;
        needsRefresh=true;
        Describe();
        UninstallPending=true;
        try
        {
            await Run("正在核對所選程式…",token=>source.Uninstall(original,selected,true,token),ReportResult,canCancel:false);
        }
        finally { UninstallPending=false; }

        void ReportResult(AppDispatch result)
        {
            if (result is AppDispatch.Stale or AppDispatch.Cancelled or AppDispatch.InstallerBusy or
                AppDispatch.InstallerUnknown) pending=null;
            Report(result switch
            {
                AppDispatch.InstallerBusy=>InstallerGate.Busy,
                AppDispatch.InstallerUnknown=>InstallerGate.Unknown,
                AppDispatch.Installer=>"已請 Windows Installer 處理。請依視窗指示操作，完成後重新整理。",
                AppDispatch.Settings=>"已請 Windows 開啟設定。請在設定中選擇要移除的程式，完成後重新整理。",
                AppDispatch.Stale=>"所選安裝記錄已變動或無法讀取，未啟動解除安裝。請重新整理。",
                AppDispatch.Cancelled=>"已取消。",
                _=>"無法確認 Windows 是否已啟動，請先檢查系統視窗並重新整理。"
            });
            Describe();
        }
    }

    private async Task Run<T>(string label,Func<CancellationToken,T> read,Action<T> publish,bool canCancel=true)
    {
        using var request=new CancellationTokenSource();
        running=request;
        BusyLabel.Text=label;
        Workspace.IsEnabled=false;
        Busy.Visibility=Visibility.Visible;
        Abort.Visibility=canCancel ? Visibility.Visible : Visibility.Collapsed;
        if (canCancel) Abort.Focus();
        try
        {
            var result=await Task.Run(()=>read(request.Token),request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (running==request) publish(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (running==request) Report("已取消讀取。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or SecurityException
            or Win32Exception or InvalidOperationException or NotSupportedException)
        {
            if (running==request) Report("無法完成核對。請檢查讀取權限後重新整理。");
        }
        finally
        {
            if (running==request)
            {
                running=null;
                Workspace.IsEnabled=true;
                Busy.Visibility=Visibility.Collapsed;
            }
        }
    }
}
