using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LocalSweep;

// Compute presentation text only when a virtualized row binds to the indexed file.
internal sealed partial record IndexedFile
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Amount => Units.Format(Size);
    public string ModifiedText => "修改時間  "+Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")+
        (ProtectedPaths.InventoryOnly(Path) ? "　·　僅供盤點" : "");
    public string Detail => $"{Path}\n{Size:N0} 位元組　{ModifiedText}";
}

public partial class FilesPage : UserControl
{
    // WPF tracks selection by item identity. Changing the keeper must never change the row's hash.
    private sealed class GroupLine(DuplicateGroup group,int number)
    {
        internal DuplicateGroup Group {get;}=group;
        internal IndexedFile? Keep {get;set;}
        public string Label => $"第 {number:N0} 組　{Group.Files.Length:N0} 份";
        public string Summary => $"每份 {Units.Format(Group.Size)}\n重複 {Units.Format(Group.RedundantBytes)}";
        public string Detail => $"每組保留一份計算，重複 {Group.RedundantBytes:N0} 位元組。";
    }

    private const string Ready="輸入本機路徑後按「掃描檔案」。掃描只讀取檔案屬性。";
    private const string InvalidMinimum="請輸入 0 以上的整數，最大為 8,796,093,022,207 MiB。";
    private FileInventory? inventory;
    private CancellationTokenSource? active;
    private CancellationTokenSource? filtering;
    private bool resumeFilter;
    private bool initialized;
    private readonly Stack<string> parents=new();
    private readonly Dictionary<IndexedFile,GroupLine> membership=[];
    // A new threshold invalidates approvals, never the known duplicates of this inventory.
    private readonly HashSet<string> duplicatePaths=new(StringComparer.OrdinalIgnoreCase);
    internal string[] DuplicatePaths=>duplicatePaths.ToArray();

    public FilesPage()
    {
        InitializeComponent();
        LargeMin.TextChanged+=(_,_)=>RefreshLarge();
        PathQuery.TextChanged+=(_,_)=>RefreshLarge();
        DupeMin.TextChanged+=(_,_)=>ResetComparison();
        LargeList.SelectionChanged+=(_,_)=>RefreshActions();
        CopyList.SelectionChanged+=(_,_)=>RefreshActions();
        PreferFolder.TextChanged+=(_,_)=>RefreshActions();
        NoReadRoots.SelectionChanged+=(_,_)=>RefreshActions();
        NoReadRoots.ItemsSource=ProtectedPaths.NoReadRoots;
        ResetScan();
        RefreshActions();
    }

    internal void Activate(string path)
    {
        if (resumeFilter) RefreshLarge();
        if (initialized) return;
        initialized=true;
        FileRoot.Text=path;
    }

    internal void Stop()
    {
        if (filtering!=null)
        {
            filtering.Cancel();
            resumeFilter=true;
        }
        CancelOperation();
    }

    private void CancelOperation()
    {
        if (active is not { IsCancellationRequested:false }) return;
        active.Cancel();
        CancelFiles.IsEnabled=false;
        var status=inventory==null ? FileStatus : DupeStatus;
        status.Text="正在取消，等待目前的讀取結束…";
    }

    private void CancelClick(object sender,RoutedEventArgs e) => CancelOperation();
    private void ScanClick(object sender,RoutedEventArgs e) => Start(false);
    private void CompareClick(object sender,RoutedEventArgs e) => Start(true);

    private void ChooseClick(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFolderDialog { Title="選擇要分析的本機資料夾", AddToRecent=false, Multiselect=false };
        if (picker.ShowDialog(Window.GetWindow(this))==true) FileRoot.Text=picker.FolderName;
    }

    private void RootKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || !ScanFiles.IsEnabled) return;
        e.Handled=true;
        Start(false);
    }

    private void RootChanged(object sender,TextChangedEventArgs e)
        => InvalidateResults();

    internal void InvalidateResults()
    {
        Stop();
        ResetScan();
        RefreshActions();
    }

    private void SwitchTab(object sender,RoutedEventArgs e)
    {
        foreach (var tab in new[]{LargeTab,DupeTab,MapTab}) tab.Tag=tab==sender ? "active" : null;
        LargePane.Visibility=Visible(sender==LargeTab);
        DupePane.Visibility=Visible(sender==DupeTab);
        MapPane.Visibility=Visible(sender==MapTab);
        RefreshActions();
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private static long? Minimum(TextBox box)
    {
        const long mib=1L<<20;
        return long.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
               n<=long.MaxValue/mib ? n*mib : null;
    }

    internal IndexedFile? ReviewedFile => active!=null || filtering!=null ? null :
        (LargePane.IsVisible ? LargeList.SelectedItem : DupePane.IsVisible ? CopyList.SelectedItem : null) as IndexedFile;
    internal TargetSpec? ReviewedTarget
    {
        get
        {
            if(ReviewedFile is not {} file || ProtectedPaths.NoRead(file.Path) ||
                ProtectedPaths.InventoryOnly(file.Path)) return null;
            if(membership.TryGetValue(file,out var line)) return line.Group.Review(file,line.Keep);
            return LargePane.IsVisible && !duplicatePaths.Contains(file.Path) ? MainWindow.AnalyzeTarget(file) : null;
        }
    }

    // A handled path with no target is protected. Only unrelated rows may use the ordinary analysis flow.
    internal bool TryReviewedPath(string path,out TargetSpec? selected)
    {
        selected=null;
        if(ProtectedPaths.NoRead(path) || ProtectedPaths.InventoryOnly(path)) return true;
        foreach(var (file,line) in membership)
        {
            if(!Scanner.Within(file.Path,path)) continue;
            if(file.Path==path && active==null) selected=line.Group.Review(file,line.Keep);
            return true;
        }
        return duplicatePaths.Any(known=>Scanner.Within(known,path));
    }

    private void ProtectionClick(object sender,RoutedEventArgs e)
    {
        ProtectionPanel.Visibility=Visible(!ProtectionPanel.IsVisible);
        if(ProtectionPanel.IsVisible) NoReadRoots.Focus();
    }

    private void ProtectClick(object sender,RoutedEventArgs e)
    {
        if(ProtectedPaths.AddNoRead(NoReadRoots.Text) is {} error)
        {
            FileStatus.Text=error;
            return;
        }
        UpdateProtection("已加入禁讀目錄。");
    }

    private void UnprotectClick(object sender,RoutedEventArgs e)
    {
        if(NoReadRoots.SelectedItem is not string path) return;
        ProtectedPaths.RemoveNoRead(path);
        UpdateProtection("已解除手動禁讀。同步目錄仍會略過。");
    }

    private void UpdateProtection(string message)
    {
        NoReadRoots.ItemsSource=ProtectedPaths.NoReadRoots;
        NoReadRoots.Text="";
        InvalidateResults();
        FileStatus.Text=message+$"本次使用期間有 {NoReadRoots.Items.Count:N0} 條手動禁讀路徑，請重新掃描。";
    }

    private void KeepClick(object sender,RoutedEventArgs e)
    {
        if(CopyList.SelectedItem is not IndexedFile file || !membership.TryGetValue(file,out var line)) return;
        line.Keep=file;
        RefreshActions();
    }

    private void PreferClick(object sender,RoutedEventArgs e)
    {
        var paths=new Exclusions();
        if(paths.Add(PreferFolder.Text) is {} error)
        {
            DupeStatus.Text=error;
            return;
        }
        int changed=0;
        foreach(var line in GroupList.Items.Cast<GroupLine>())
        {
            var matches=line.Group.Files.Where(file=>paths.Matches(Path.GetDirectoryName(file.Path)!)).Take(2).ToArray();
            if(matches.Length!=1) continue;
            line.Keep=matches[0];
            changed++;
        }
        DupeStatus.Text=$"已指定 {changed:N0} 組保留檔。零份或多份符合的群組維持原設定，請逐組核對。";
        RefreshActions();
    }

    private void RefreshActions()
    {
        bool busy=active!=null;
        var line=GroupList.SelectedItem as GroupLine;
        Keeper.Text=line==null ? "" : line.Keep is {} keep ? "本組保留　"+keep.Path : "本組尚未指定保留檔";
        KeepCopy.IsEnabled=!busy && line!=null && CopyList.SelectedItem is IndexedFile file && file!=line.Keep;
        PreferCopies.IsEnabled=!busy && line!=null && !string.IsNullOrWhiteSpace(PreferFolder.Text);
        PreferFolder.IsEnabled=Protection.IsEnabled=ProtectionPanel.IsEnabled=!busy;
        Unprotect.IsEnabled=NoReadRoots.SelectedItem!=null;
        ReviewSelected.IsEnabled=ReviewedTarget!=null;
        ReviewSelected.ToolTip=ReviewSelected.IsEnabled ? "另行演練及確認，只處理所選的一份檔案。" :
            ReviewedFile is {} chosen && ProtectedPaths.InventoryOnly(chosen.Path) ? "虛擬磁碟與模型僅供盤點。" :
            DupePane.IsVisible || ReviewedFile is {} other && duplicatePaths.Contains(other.Path)
                ? "請在重複檔案清單指定保留檔，再選取同組另一份。" : "請從大型或重複檔案清單選取檔案。";
        FileRoot.IsEnabled=ChooseRoot.IsEnabled=LargeTab.IsEnabled=DupeTab.IsEnabled=MapTab.IsEnabled=!busy;
        LargeMin.IsEnabled=PathQuery.IsEnabled=DupeMin.IsEnabled=!busy;
        ScanFiles.Visibility=Visible(!busy);
        ScanFiles.IsEnabled=!busy && !string.IsNullOrWhiteSpace(FileRoot.Text);
        ScanFiles.Content=inventory==null ? "掃描檔案" : "重新掃描";
        CancelFiles.Visibility=Progress.Visibility=Visible(busy);
        CancelFiles.IsEnabled=busy && active?.IsCancellationRequested!=true;
        FindCopies.IsEnabled=!busy && inventory?.Files.Length>=2 && Minimum(DupeMin)!=null;
        FindCopies.ToolTip=FindCopies.IsEnabled ? "比對所有符合大小的檔案，不套用「大型檔案」的路徑搜尋。" : DupeStatus.Text;
    }

    private void ResetScan()
    {
        inventory=null;
        duplicatePaths.Clear();
        FileStatus.Foreground=(Brush)FindResource("Muted");
        FileStatus.Text=Ready;
        RefreshLarge();
        ResetComparison();
        parents.Clear();
        ShowFolder(null);
    }

    private void ResetComparison()
    {
        membership.Clear();
        GroupList.ItemsSource=CopyList.ItemsSource=null;
        DupeStatus.Text=Minimum(DupeMin)==null ? InvalidMinimum :
            inventory==null ? "請先掃描本機資料夾。" :
            inventory.Files.Length<2 ? "本次掃描不足兩個檔案，無法比對。" :
            "設定大小後按「讀取並比對」，查看每組的所有路徑。";
        RefreshActions();
    }

    private async void Start(bool compare)
    {
        if (active!=null || (compare ? !FindCopies.IsEnabled : !ScanFiles.IsEnabled)) return;
        if (compare) ResetComparison();
        else ResetScan();
        var status=compare ? DupeStatus : FileStatus;
        using var request=new CancellationTokenSource();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(request.Token,timeout.Token);
        var token=linked.Token;
        active=request;
        RefreshActions();
        status.Text=compare ? "正在比對檔案內容…" : "正在掃描本機檔案屬性…";
        var progress=new Progress<string>(text=>
        {
            if (active==request && !token.IsCancellationRequested) status.Text=text;
        });
        try
        {
            // Give the dispatcher a chance to process navigation and cancellation before opening files.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (compare)
            {
                var result=await DuplicateFinder.FindAsync(inventory!,Minimum(DupeMin)!.Value,progress,token);
                token.ThrowIfCancellationRequested();
                var lines=result.Groups.Select((group,i)=>new GroupLine(group,i+1)).ToArray();
                foreach(var line in lines)
                    foreach(var file in line.Group.Files)
                    {
                        membership.Add(file,line);
                        duplicatePaths.Add(file.Path);
                    }
                GroupList.ItemsSource=lines;
                if (result.Groups.Length>0) GroupList.SelectedIndex=0;
                status.Text=result.Groups.Length==0 ? "未找到內容相同的檔案。" :
                    $"{result.Groups.Length:N0} 組　重複 {Units.Format(result.RedundantBytes)}（每組扣除一份）";
                if (result.Skipped>0) status.Text+=$"　比對略過 {result.Skipped:N0} 項，請重新掃描。";
            }
            else
            {
                var result=await FileInventory.ScanAsync(FileRoot.Text,progress,token);
                token.ThrowIfCancellationRequested();
                inventory=result;
                bool partial=result.Errors>0 || result.Skipped>0;
                status.Text=partial && result.Files.Length==0 ? "沒有可確認的檔案" :
                    $"已掃描 {result.Files.Length:N0} 個檔案　共 {Units.Format(result.Bytes)}";
                if (partial)
                {
                    status.Foreground=Brushes.SaddleBrown;
                    status.Text+=$"　部分結果 · 略過 {result.Skipped:N0} 項，讀取失敗 {result.Errors:N0} 項";
                }
                RefreshLarge();
                ResetComparison();
                ShowFolder(result.Root);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            status.Text=request.IsCancellationRequested ? "已取消，可重新開始。" : "讀取超過 30 分鐘，請縮小範圍再試。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                     NotSupportedException or OverflowException or System.Security.SecurityException)
        {
            status.Text=compare ? "比對失敗，請檢查存取權限並重新掃描。" :
                "無法掃描，請確認本機路徑與讀取權限，避開禁讀、同步、離線、連結或網路磁碟。";
        }
        finally
        {
            active=null;
            RefreshActions();
        }
    }

    private async void RefreshLarge()
    {
        filtering?.Cancel();
        filtering=null;
        resumeFilter=false;
        LargeList.ItemsSource=null;
        if (Minimum(LargeMin) is not long minimum) LargeStatus.Text=InvalidMinimum;
        else if (inventory is not { } snapshot) LargeStatus.Text="掃描後可依大小與完整路徑篩選。設為 0 MiB 可查看所有檔案。";
        else
        {
            using var request=new CancellationTokenSource();
            filtering=request;
            var token=request.Token;
            var query=PathQuery.Text;
            LargeStatus.Text="正在篩選檔案…";
            try
            {
                // Let queued edits invalidate this request before starting background work.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (token.IsCancellationRequested) return;
                var files=await Task.Run(()=>snapshot.Large(minimum,query,token),token);
                if (token.IsCancellationRequested || inventory!=snapshot || filtering!=request) return;
                LargeList.ItemsSource=files;
                LargeStatus.Text=files.Length==0 ? "沒有符合條件的檔案，請調低大小門檻或清除搜尋。" :
                    $"符合 {files.Length:N0} 個檔案　·　依檔案大小遞減";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (filtering==request) { filtering=null; RefreshActions(); }
            }
        }
    }

    private void GroupChanged(object sender,SelectionChangedEventArgs e)
    {
        CopyList.SelectedIndex=-1;
        CopyList.ItemsSource=(GroupList.SelectedItem as GroupLine)?.Group.Files;
        RefreshActions();
    }

    private void ShowFolder(string? path)
    {
        var items=path==null ? [] : inventory!.Children(path);
        MapBack.IsEnabled=parents.Count>0;
        MapPath.Text=path ?? "";
        MapTotal.Text=items.Length==0 ? "" : Units.Format(items[0].Total);
        MapList.ItemsSource=Treemap.Populate(MapCanvas,items,ItemClick,Locate);
        MapEmpty.Visibility=Visible(MapCanvas.Children.Count==0);
        MapEmpty.Text=path==null ? "請先掃描本機資料夾。" :
            items.Length==0 ? "這一層沒有可列出的項目。" : "沒有可繪製面積的項目，請查看右側清單。";
        MapHint.Text="面積代表檔案大小。點選資料夾進入下一層，點選檔案查看路徑。";
    }

    private void BackClick(object sender,RoutedEventArgs e)
    {
        if (parents.TryPop(out var parent)) ShowFolder(parent);
    }

    private void MapResized(object sender,SizeChangedEventArgs e) => Treemap.Arrange(MapCanvas);

    private void ListKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || MapList.SelectedItem is not Treemap.Entry entry) return;
        e.Handled=true;
        Inspect(entry);
    }

    private void ItemClick(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext:Treemap.Entry entry }) Inspect(entry);
    }

    private void Inspect(Treemap.Entry entry)
    {
        if (entry.Item is { IsDir:true, Available:true })
        {
            parents.Push(MapPath.Text);
            ShowFolder(entry.Item.Path);
            return;
        }
        Locate(entry);
    }

    private void Locate(Treemap.Entry entry)
    {
        MapList.SelectedItem=entry;
        MapList.ScrollIntoView(entry);
        MapHint.Text=entry.Detail;
    }
}
