using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LocalSweep;

public partial class MainWindow : Window
{
    private enum Page { Home, Analysis, Preview, Review, Simulation, History, Apps, Files }
    private readonly Scanner scanner;
    private readonly Func<Volume[]> readVolumes;
    internal Func<string,CancellationToken,bool,bool,Task<Batch>> ReadScan {get;init;}
    internal Action<Window,object> SaveReport {get;init;}=ArchiveWindow.SaveJson;
    private readonly ReviewModel review = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch elapsed = new();
    private CancellationTokenSource? active;
    private Batch? result;
    private bool closing, large, loadingDrives;
    private Page current;
    private string? chosenRoot;
    private string? message;

    public MainWindow() : this(new Scanner(),new WindowsRecycleBin())
    {
        AppsView.EnableWindows();
        LoadPreferences();
        Loaded+=(_,_)=>RefreshHealth();
    }

    public MainWindow(Scanner scanner) : this(scanner,null) { }

    private readonly IRecycleBin? recycleBin;
    internal MainWindow(Scanner scanner,IRecycleBin? bin,Func<Volume[]>? readVolumes=null)
    {
        recycleBin=bin;
        this.scanner = scanner;
        ReadScan=scanner.ScanAsync;
        this.readVolumes=readVolumes ?? (()=>Volume.Read().ToArray());
        InitializeComponent();
        Viewport.Fit(this);
        VersionLabel.Text="LocalSweep   v"+UpgradeClient.Current;
        Health.Text="未知";
        Closed+=(_,_)=>healthCheck?.Cancel();
        AppsView.PreviewRequested+=PreviewResidue;
        AppsView.Advanced.Click+=AdvancedClick;
        FilesView.ReviewSelected.Click+=ReviewUsage;
        FilesView.ReviewBatch.Click+=ReviewUsage;
        FilesView.ReviewCopies.Click+=ReviewUsage;
        FilesView.CanStart=()=>active==null && OwnedWindows.Count==0 && !AppsView.UninstallPending;
        var guarded=new[]{NavMaintenance,NavArchive,NavExtended,ProjectTool,InstallerTool,AppsView.Advanced,AppsView.Confirm}
            .Select(button=>(button,button.ToolTip)).ToArray();
        FilesView.ActivityChanged+=phase=>
        {
            FilesNavLabel.Text="空間分析"+phase;
            foreach(var (button,hint) in guarded)
            {
                button.IsEnabled=!FilesView.IsReading;
                button.ToolTip=FilesView.IsReading ? "請等候空間分析完成，或回到空間分析取消作業。" : hint;
            }
        };
        Simulation.RunSimulation.Click += RunDryRun;
        Simulation.CanExecuteCleanup=bin!=null;
        Simulation.PrepareCleanup.Click += ConfirmCleanup;
        History.RestoreOne.Click += ConfirmRestore;
        History.RestoreAll.Click += ConfirmRestore;
        History.OpenBin.Click += OpenRecycleBin;
        History.Remeasure.Click += MeasureAgain;
        History.Remeasure.IsEnabled=bin!=null;
        if (bin==null) History.Remeasure.ToolTip="目前沒有可用的量測服務。";
        History.StartHere.Click += (_,_)=>ShowPage(Page.Home);
        Simulation.ReviewAction.Click += (_,_) => ShowPage(review.CurrentReview.Entries.Length==0 ? Page.Preview : Page.Review);
        Width = Math.Min(Width,SystemParameters.WorkArea.Width);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height);
        review.Changed += () =>
        {
            SelectedCount.Text = review.SelectedCount;
            SelectedSize.Text = review.SelectedSize;
            UpdateCategoryChecks();
            Simulation.Reset();
        };
        timer.Tick += (_,_) => UpdateTime();
        LoadDrives(initial: true);
        ResetResults();
        ShowPage(Page.Home);
    }

    private void LoadDrives(bool initial = false)
    {
        var volumes = readVolumes();
        var drive = volumes.FirstOrDefault(v=>Target.Text.StartsWith(v.Root,StringComparison.OrdinalIgnoreCase)) ?? volumes.FirstOrDefault();
        // A refresh updates capacity only. Mark a row selected only for an exact root.
        loadingDrives = true;
        try
        {
            Drives.ItemsSource = volumes;
            Drives.SelectedItem = initial ? drive : volumes.FirstOrDefault(v=>Target.Text.Equals(v.Root,StringComparison.OrdinalIgnoreCase));
        }
        finally { loadingDrives = false; }
        if (drive == null)
        {
            DriveName.Text = "沒有可讀取的磁碟";
            Free.Text = UsedPercent.Text = "—";
            DriveSummary.Text = "請連接磁碟後重新整理。";
            FillArc.Data = null;
            return;
        }
        ShowVolume(drive);
        if (initial) Target.Text = drive.Root;
    }

    private void RefreshDrives(object sender,RoutedEventArgs e)
    {
        LoadDrives();
        if (recycleBin is WindowsRecycleBin) RefreshHealth();
    }

    private void ExportVolumesClick(object sender,RoutedEventArgs e)
    {
        if(Available && current==Page.Home && Drives.ItemsSource is Volume[] volumes)
            SaveReport(this,CommandRouter.Envelope("analyze",volumes));
    }

    private void ExportAnalysisClick(object sender,RoutedEventArgs e)
    {
        if(Available && current==Page.Analysis && ExportAnalysis.IsEnabled && result?.Disk is {} disk)
            SaveReport(this,CommandRouter.Envelope("analyze",disk));
    }

    private CancellationTokenSource? healthCheck;
    private async void RefreshHealth()
    {
        healthCheck?.Cancel();
        using var request=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        healthCheck=request;
        Health.Text="量測中…";
        try
        {
            var sample=await StatusSampler.SnapshotAsync(request.Token);
            if (healthCheck!=request) return;
            Health.Text=sample.HealthScore is int score ? $"{score} / 100　·　{sample.CollectedAt:HH:mm}" : "未知";
            Health.ToolTip=sample.HealthBasis+"\n"+string.Join("\n",sample.Warnings);
        }
        catch (Exception)
        {
            if (healthCheck==request) {Health.Text="未知";Health.ToolTip="未能完整讀取系統狀態，請重新整理或前往即時監控。";}
        }
        finally { if (healthCheck==request) healthCheck=null; }
    }

    private void DriveSelected(object sender,SelectionChangedEventArgs e)
    {
        if (loadingDrives || Drives.SelectedItem is not Volume drive) return;
        ShowVolume(drive);
        Target.Text = drive.Root;
    }

    private void ShowVolume(Volume drive)
    {
        DriveName.Text = drive.Label;
        Free.Text = Units.Format(drive.Free);
        DriveSummary.Text = $"已使用 {Units.Format(drive.Total-drive.Free)}     /     總容量 {Units.Format(drive.Total)}";
        UsedPercent.Text = $"{drive.Percent:0.#}%";
        double fraction = Math.Clamp(drive.Percent/100,0,.99999);
        double rad = fraction * Math.Tau;
        var curve = new PathFigure { StartPoint = new Point(87,7) };
        curve.Segments.Add(new ArcSegment(new Point(87+80*Math.Sin(rad),87-80*Math.Cos(rad)),new Size(80,80),
            0,fraction > .5,SweepDirection.Clockwise,true));
        FillArc.Data = fraction == 0 ? null : new PathGeometry([curve]);
    }

    private void TargetChanged(object sender,TextChangedEventArgs e)
    {
        if (!IsInitialized || active != null) return;
        message = null;
        if (result != null) ResetResults();
        if (Drives.SelectedItem is Volume selected && !Target.Text.Equals(selected.Root,StringComparison.OrdinalIgnoreCase))
            Drives.SelectedItem = null;
        var drive = Drives.Items.OfType<Volume>().FirstOrDefault(v=>Target.Text.StartsWith(v.Root,StringComparison.OrdinalIgnoreCase));
        if (drive != null) ShowVolume(drive);
        ShowPage(current);
    }

    private void ResetResults()
    {
        result = null;
        chosenRoot = null;
        large = false;
        review.Reset(null);
        ResetReview();
        UsageList.ItemsSource = null;
        PreviewList.ItemsSource = null;
        RefreshCategories();
    }

    private void PreviewResidue(string leaf)
    {
        if (active!=null || current!=Page.Apps || OwnedWindows.Count!=0) return;
        if (result!=null && MessageBox.Show(this,"掃描此快取會取代目前的清理清單與勾選，排除清單會保留。要繼續嗎？",
            "切換清理範圍",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        DeepMode.IsChecked=false;
        ShowPage(Page.Preview);
        Start(leaf);
    }

    private void Navigate(object sender,RoutedEventArgs e)
    {
        if (active!=null || OwnedWindows.Count!=0) return;
        var next=sender==NavFiles ? Page.Files : sender==NavApps ? Page.Apps :
            sender == NavHome ? Page.Home : sender == NavAnalysis ? Page.Analysis :
            sender == NavHistory || sender == StepResults ? Page.History :
            sender == NavSimulation || sender == GoSimulation ? Page.Simulation :
            sender == NavReview || sender == GoReview ? Page.Review : Page.Preview;
        if (next==current && next is Page.Files or Page.Apps) return;
        ShowPage(next);
        if (next==Page.Files) FilesView.Activate(Target.Text,review.CopyExclusions());
        if (next==Page.Apps) AppsView.Activate();
    }

    private static Visibility VisibleIf(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPage(Page page)
    {
        if (current==Page.Apps && page!=Page.Apps) AppsView.Stop();
        current = page;
        bool busy = active != null;
        foreach (var nav in Navigation.Children.OfType<Button>()) nav.Tag=null;
        var tab = page switch { Page.Home=>NavHome, Page.Analysis or Page.Files=>NavFiles, Page.History=>NavHistory,
            Page.Apps=>NavApps, _=>NavPreview };
        tab.Tag = "active";
        Workflow.Visibility=VisibleIf(!busy && page is Page.Home or Page.Preview or Page.Review or Page.Simulation);
        StepPreview.Tag=page==Page.Preview ? "active" : null;
        NavReview.Tag=page==Page.Review ? "active" : null;
        NavSimulation.Tag=page==Page.Simulation ? "active" : null;
        SettingsLinks.Visibility=VisibleIf(!busy && page==Page.History);
        Safety.Visibility=VisibleIf(page!=Page.History);
        NavAnalysis.Visibility=VisibleIf(!busy && page is Page.Files or Page.Preview or Page.Home);
        Heading.Text = page switch { Page.Home => "首頁總覽", Page.Analysis => "空間分析 · 掃描摘要", Page.Review => "智慧清理 · 核對",
            Page.Simulation => "智慧清理 · 演練與確認", Page.History => "紀錄與設定", Page.Apps=>"應用程式", Page.Files=>"空間分析", _ => "智慧清理" };
        Subtitle.Text = page switch
        {
            Page.Home => "快速掃描只查一般候選。完整掃描含深層與空間分析。",
            Page.Apps => "查看已安裝的桌面程式，透過 Windows 解除安裝，或檢查疑似殘留的快取。",
            Page.Files => "切換頁面仍會繼續掃描。只讀取檔案，移至回收筒前需另行核對與確認。",
            Page.Analysis => "依占用空間排序。雙擊資料夾可掃描下一層。",
            Page.Review => "核對全部勾選項目的檔案屬性。容量依掃描時的大小試算，不會刪除檔案。",
            Page.Simulation => "先執行唯讀演練，再檢查清單。確認後才會將檔案移至資源回收筒。",
            Page.History => "本次回收與復原報告。歷史僅供查閱，無法用於復原。",
            _ => "預設一般掃描。可勾選深層掃描，或另查專案與安裝包。"
        };
        Home.Visibility = VisibleIf(!busy && page == Page.Home);
        Analysis.Visibility = VisibleIf(!busy && page == Page.Analysis);
        ExportAnalysis.IsEnabled=!busy && result is {DiskError:null,Disk:{Status:not "unavailable"}};
        ExportAnalysis.ToolTip=ExportAnalysis.IsEnabled ?
            "另存這次分析的本層項目與大型檔案，含完整路徑及掃描狀態。" :
            "請按「開始掃描」或「重新掃描」以取得磁碟分析結果。快速掃描不含磁碟分析。";
        PreviewPanel.Visibility = VisibleIf(!busy && page == Page.Preview);
        ReviewPanel.Visibility = VisibleIf(!busy && page == Page.Review);
        Simulation.Visibility = VisibleIf(!busy && page==Page.Simulation);
        History.Visibility = VisibleIf(!busy && page==Page.History);
        AppsView.Visibility=VisibleIf(!busy && page==Page.Apps);
        FilesView.Visibility=VisibleIf(!busy && page==Page.Files);
        Toolbar.Visibility = VisibleIf(page is Page.Home or Page.Analysis or Page.Preview);
        DeepMode.Visibility=Toolbar.Visibility;
        DeepMode.IsEnabled=!busy;
        bool canCompare = chosenRoot!=null && result?.Preview!=null;
        CompareScan.Visibility = VisibleIf(canCompare);
        CompareScan.IsEnabled = CompareReview.IsEnabled = canCompare && !busy;
        CompareReview.ToolTip = canCompare ? "重新掃描相同範圍，可選擇保留相符的勾選。" : "請先完成一次有清理預覽的掃描。";
        BusyPanel.Visibility = VisibleIf(busy);
        Navigation.IsEnabled = Toolbar.IsEnabled = !busy;
        StartScan.IsEnabled = QuickScan.IsEnabled = FullScan.IsEnabled = !string.IsNullOrWhiteSpace(Target.Text);
        const string missingPath="請先輸入完整的本機路徑或選擇資料夾。";
        StartScan.ToolTip=StartScan.IsEnabled ? "依深層掃描選項分析路徑及清理候選。" : missingPath;
        QuickScan.ToolTip=QuickScan.IsEnabled ? "只掃描目前路徑內的一般清理候選，略過磁碟分析。" : missingPath;
        FullScan.ToolTip=FullScan.IsEnabled ? "深層掃描目前路徑，並計算空間占用。仍須另行確認清理。" : missingPath;
        ScanLabel.Text = result == null ? "開始掃描" : "重新掃描";
        Up.Visibility = VisibleIf(page != Page.Home && chosenRoot != null && Directory.GetParent(chosenRoot) != null);
        NoticeText.Text = busy ? null : message;
        Notice.Visibility = VisibleIf(Toolbar.Visibility==Visibility.Visible && !string.IsNullOrEmpty(NoticeText.Text));
        if (!busy && page==Page.Home)
        {
            if (result?.Preview is {} preview)
            {
                RecentResult.Text=$"{(preview.Deep ? "深層" : "一般")}　{review.Rows.Length:N0} 項 · {Units.Format(review.Total)}";
                RecentResult.ToolTip=chosenRoot+"\n已扣除目前排除的候選，包含僅分析和暫停項目。";
            }
            else if (string.IsNullOrEmpty(RecentResult.Text)) RecentResult.Text="尚無候選結果";
            if (History.Batches.Items.OfType<ExecutionReport>().FirstOrDefault() is {} last)
            {
                RecentAction.Text=$"{(last.Restoring ? "復原" : "回收")} {Units.Format(last.Amount)} · 可用 {DriveReading.Change(last.Difference)}";
                RecentAction.ToolTip=last.Label+"\n"+last.Space.Summary;
            }
        }
        if (!busy && page == Page.Analysis) ShowAnalysis();
        if (!busy && page == Page.Preview) ShowPreview();
        if (!busy && page == Page.Review) ShowReview();
        if (!busy && page == Page.Simulation) Simulation.ShowPlan(review, result?.Preview?.ReadErrors ?? 0);
    }

    private void PickFolder(object sender,RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "選擇要掃描的本機資料夾", AddToRecent = false, Multiselect = false };
        if (picker.ShowDialog(this) == true) Target.Text = picker.FolderName;
    }

    private void PathKey(object sender,KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !StartScan.IsEnabled) return;
        e.Handled = true;
        Start();
    }
    private void ScanClick(object sender,RoutedEventArgs e) => Start();
    private void DashboardScan(object sender,RoutedEventArgs e)
    {
        if (!Available || current!=Page.Home || !StartScan.IsEnabled) return;
        DeepMode.IsChecked=sender==FullScan;
        ShowPage(Page.Preview);
        Start(previewOnly:sender==QuickScan);
    }
    private void UpClick(object sender,RoutedEventArgs e)
    {
        if (chosenRoot != null && Directory.GetParent(chosenRoot) is { } parent) Start(parent.FullName);
    }
    private void GoDeeper(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Usage { IsDir:true } row }) Start(row.Path);
    }
    private void OpenRow(object sender,MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(UsageList,source) is ListBoxItem { DataContext: Usage { IsDir:true } row })
            Start(row.Path);
    }
    private void UsageKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter && UsageList.SelectedItem is Usage { IsDir:true } row) { e.Handled=true; Start(row.Path); }
    }

    private void UpdateTime()
    {
        string action = checking ? $"已核對 {BusyProgress.Value:N0} / {BusyProgress.Maximum:N0} 個檔案" : "正在讀取目錄與檔案大小";
        if (simulating)
        {
            int count=(int)(BusyProgress.Maximum/2);
            int done=(int)BusyProgress.Value;
            action=done<count ? $"第一輪核對  ·  {done:N0} / {count:N0} 個" : $"最後核對  ·  {done-count:N0} / {count:N0} 個";
        }
        if (executing) action=BusyProgress.IsIndeterminate ? "正在更新掃描結果" :
            $"已處理 {BusyProgress.Value:N0} / {BusyProgress.Maximum:N0} 個檔案";
        BusyTime.Text = $"{action}   ·   已耗時 {(int)elapsed.Elapsed.TotalSeconds:N0} 秒";
    }

    private async void Start(string? path = null,bool previewOnly=false)
    {
        if (active != null) return;
        var next = current == Page.Preview ? Page.Preview : Page.Analysis;
        if (path != null) Target.Text = path;
        var target = Target.Text;
        ResetResults();
        using var request = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token,timeout.Token);
        active = request;
        message = null;
        BusyTitle.Text = previewOnly ? "正在快速掃描一般清理候選" : "正在分析空間與清理候選";
        BusyProgress.IsIndeterminate = true;
        CancelScan.Content = "取消掃描";
        CancelScan.IsEnabled = true;
        elapsed.Restart();
        UpdateTime();
        timer.Start();
        ShowPage(current);
        try
        {
            var batch = await ReadScan(target,linked.Token,DeepMode.IsChecked==true,previewOnly);
            linked.Token.ThrowIfCancellationRequested();
            if (active != request) return;
            chosenRoot = Scanner.LocalDirectory(target);
            Target.Text = chosenRoot;
            Target.CaretIndex = Target.Text.Length;
            Target.ScrollToEnd();
            result = batch;
            review.Reset(batch.Preview);
            RefreshCategories();
            message = ScanNotes(batch);
            current = next;
        }
        catch (OperationCanceledException)
        {
            message = timeout.IsCancellationRequested ? "掃描已逾時，請縮小範圍再試。" : "掃描已取消。可以更換路徑或重新掃描。";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception)
        {
            message = ex.GetType()==typeof(IOException) && ex.Message.StartsWith("請選擇") ? ex.Message :
                "找不到可讀取的本機資料夾。請檢查路徑、權限，並避開連結或網路磁碟。";
        }
        finally
        {
            timer.Stop();
            elapsed.Stop();
            active = null;
            if (closing) Close();
            else ShowPage(current);
        }
    }
    private static string ScanNotes(Batch batch)
    {
        var notes = new List<string>();
        if (batch.DiskError != null) notes.Add(batch.DiskError);
        if (batch.PreviewError != null) notes.Add(batch.PreviewError);
        if (batch.Disk is {Status:not "complete"} report)
            notes.Add("磁碟分析：" + Units.Coverage(report.Status) + "。部分位置可能沒有讀取權限，容量只含已讀項目。");
        if (batch.Preview is { } preview && (preview.Skipped>0 || preview.ReadErrors>0))
            notes.Add($"預覽共略過 {preview.Skipped:N0} 項，其中 {preview.ReadErrors:N0} 項讀取失敗。");
        return string.Join(" ",notes);
    }

    private void CancelClick(object sender,RoutedEventArgs e)
    {
        CancelScan.IsEnabled = false;
        BusyTitle.Text = executing ? "正在停止，等候目前的操作完成…" :
            simulating ? "正在停止演練…" : comparing ? "正在停止比較…" : checking ? "正在停止核對…" : "正在停止掃描…";
        active?.Cancel();
    }
    private bool exitApproved;
    internal string ExitWarning()
    {
        var changes=archive.Compare(review.ExcludedPaths);
        var notes=new List<string>();
        if (changes.Dirty) notes.Add(changes.Description+"。關閉後會失去未儲存的排除變更。可先至「紀錄與設定」儲存快照。");
        if (History.Outstanding() is {Length:>0} outstanding) notes.Add(outstanding);
        return notes.Count==0 ? "" : string.Join("\n\n",notes)+"\n\n";
    }
    private void OnClosing(object? sender,CancelEventArgs e)
    {
        if (!executing && !exitApproved && recycleBin is WindowsRecycleBin && ExitWarning() is {Length:>0} warning)
        {
            if (MessageBox.Show(this,warning+"確定要關閉 LocalSweep？","關閉前請核對",MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) { e.Cancel=true;return; }
            exitApproved=true;
        }
        if (current==Page.Apps) AppsView.Stop();
        FilesView.Stop();
        if (active == null) return;
        if (executing)
        {
            e.Cancel=true;
            CancelClick(CancelScan,new RoutedEventArgs());
            return;
        }
        closing = true;
        e.Cancel = true;
        active.Cancel();
    }
    private void ChangeView(object sender,RoutedEventArgs e)
    {
        large = sender == BySize;
        ShowAnalysis();
    }

    private void ShowAnalysis()
    {
        var disk = result?.Disk;
        TotalSize.Text = disk == null || disk.Status=="unavailable" ? "—" : Units.Format(disk.Size);
        FileCount.Text = disk == null || disk.Status=="unavailable" ? "—" : disk.Count.ToString("N0");
        CandidateSize.Text = result?.Preview == null ? "—" : Units.Format(review.Total);
        ByFolder.Style = (Style)FindResource(!large ? "Main" : typeof(Button));
        BySize.Style = (Style)FindResource(large ? "Main" : typeof(Button));
        var rows = large ? disk?.Large : disk?.Items;
        UsageList.ItemsSource = rows;
        UsageEmpty.Text = result == null ? "請先選擇路徑，再按「開始掃描」。" :
            disk==null && result.DiskError==null ? "快速掃描略過磁碟分析。按「重新掃描」取得本層占用。" :
            disk == null || disk.Status == "unavailable" ? "目前沒有可用的分析結果。" :
            large ? "這個範圍沒有引擎列出的大型檔案。" :
            disk.Status == "partial" ? "沒有可讀的項目。" : "這個資料夾沒有列出的項目。";
        UsageEmpty.Visibility = VisibleIf(rows is not {Length:>0});
        UpdateHint();
    }
    private void ShowUsagePath(object sender,SelectionChangedEventArgs e) => UpdateHint();
    private void UpdateHint()
    {
        ItemHint.Text = UsageList.SelectedItem is Usage row ? row.Path :
            large ? "顯示引擎篩選的大型檔案。選取可查看完整路徑。" :
            "占比以本次掃描為準。清理預覽的排除清單不影響磁碟占用。";
        ItemHint.TextTrimming = TextTrimming.CharacterEllipsis;
        ItemHint.TextWrapping = TextWrapping.NoWrap;
        ItemHint.ToolTip = ItemHint.Text;
    }

    private CategoryNode[] groups = [], categories = [];
    private CategoryNode? filter;
    private bool syncingCategories;

    private void RefreshCategories()
    {
        var expanded=groups.Where(g=>g.Expanded).Select(g=>g.Name).ToHashSet();
        groups=CategoryNode.Build(review.Rows);
        categories=groups.SelectMany(g=>g.Children).ToArray();
        foreach (var group in groups) group.Expanded=groups.Length==1 || expanded.Contains(group.Name);
        // Keep a filter when editing exclusions, but never carry it into a new scan.
        var next=active==null && filter!=null
            ? (filter.Children.Length>0 ? groups : categories).FirstOrDefault(n=>n.Group==filter.Group && n.Name==filter.Name)
            : null;
        var repeated=categories.GroupBy(n=>n.Name).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        syncingCategories=true;
        try
        {
            Categories.ItemsSource=new[]{"全部分類"}.Concat(categories.Select(n=>
                repeated.Contains(n.Name) ? $"{n.Group} · {n.Name}" : n.Name)).ToArray();
            CategoryTree.ItemsSource=groups;
        }
        finally { syncingCategories=false; }
        SetCategoryFilter(next);
        ClearSelected.IsEnabled=groups.Any(g=>g.Chosen!=false);
        string Amount(long bytes)=>result?.Preview==null ? "—" : Units.Format(bytes);
        long selectable=review.Rows.Where(r=>r.File.CanSelect).Sum(r=>r.File.Size);
        long analysis=review.Rows.Where(r=>r.File.Rule.Access==RuleAccess.AnalyzeOnly).Sum(r=>r.File.Size);
        CandidateSize.Text=IdentifiedSize.Text=Amount(review.Total);
        ActionableSize.Text=Amount(selectable);
        AnalysisOnlySize.Text=Amount(analysis);
        HeldSize.Text=Amount(review.Total-selectable-analysis);
        if (current==Page.Review && active==null) ShowReview();
    }

    private void UpdateCategoryChecks()
    {
        foreach (var node in categories) node.Refresh();
        foreach (var node in groups) node.Refresh();
        ClearSelected.IsEnabled=groups.Any(g=>g.Chosen!=false);
    }

    private void SetCategoryFilter(CategoryNode? node)
    {
        syncingCategories=true;
        try
        {
            if (filter!=null && filter!=node) filter.Selected=false;
            filter=node;
            if (node!=null)
            {
                if (node.Children.Length==0) groups.First(g=>g.Name==node.Group).Expanded=true;
                node.Selected=true;
            }
            bool parent=node is { Children.Length:>0 };
            Categories.SelectedIndex=node==null ? 0 : parent ? -1 : Array.IndexOf(categories,node)+1;
            GroupLabel.Text=parent ? $"{node!.Name} · 全部" : "";
        }
        finally { syncingCategories=false; }
        if (current==Page.Preview && active==null) ShowPreview();
    }

    private void PickCategory(object sender,RoutedPropertyChangedEventArgs<object> e)
    {
        if (!syncingCategories && e.NewValue is CategoryNode node) SetCategoryFilter(node);
    }

    private void ToggleCategory(object sender,RoutedEventArgs e)
    {
        if (sender is CheckBox {DataContext:CategoryNode {CanSelect:true} node})
            review.SetAll(node.Rows.Where(r=>r.File.CanSelect),node.Chosen!=true);
    }

    private void DetailsClick(object sender,RoutedEventArgs e)
    {
        if (OwnedWindows.Count != 0 || active != null || sender is not Button button) return;
        var row = button.DataContext is ReviewEntry entry ? entry.Row : button.DataContext as CandidateRow;
        if (row == null) return;
        if (new DetailsWindow(review,row,button.DataContext as ReviewEntry) { Owner=this }.ShowDialog()==true)
            RefreshCategories();
    }

    private void ManageClick(object sender,RoutedEventArgs e)
    {
        if (OwnedWindows.Count != 0 || active != null) return;
        new ExclusionsWindow(review,archive) { Owner=this }.ShowDialog();
        RefreshCategories();
    }

    private void ShowPreview()
    {
        var filtered = filter?.Rows ?? review.Rows;
        PreviewList.ItemsSource = filtered;
        PreviewEmpty.Visibility = VisibleIf(filtered.Length==0);
        PreviewEmpty.Text = result == null ? "選擇路徑後按「開始掃描」，即可預覽候選項目。" :
            result.Preview == null ? "目前無法取得預覽。" :
            review.Hidden > 0 ? "所有候選都已排除。可在「排除清單」解除。" : "這個範圍內沒有符合規則的候選檔案。";
        ManageExclusions.Content = $"排除清單 ({review.ExcludedPaths.Length:N0})";
        var difference=archive.Compare(review.ExcludedPaths);
        ManageExclusions.ToolTip=difference.Description+"。請到「紀錄與設定」儲存快照。";
        PreviewNote.Text = result?.Preview == null ? difference.Description
            : $"{(result.Preview.Deep?"深層":"一般")}掃描　{filtered.Length:N0} 個  ·  {Units.Format(filter?.Bytes ?? review.Total)}　排除 {review.Hidden:N0} 個";
        SelectVisible.IsEnabled = filtered.Any(r=>r.File.CanSelect);
        SelectVisible.ToolTip = SelectVisible.IsEnabled ? "勾選目前篩選範圍內的所有可選檔案。" : "目前清單沒有可勾選的項目。";
        Categories.IsEnabled = review.Rows.Length > 0;
    }
    private void FilterPreview(object sender,SelectionChangedEventArgs e)
    {
        if (IsInitialized && !syncingCategories && Categories.SelectedIndex>=0)
            SetCategoryFilter(Categories.SelectedIndex==0 ? null : categories[Categories.SelectedIndex-1]);
    }
    private void ToggleAll(object sender,RoutedEventArgs e)
    {
        if (sender == SelectVisible) review.SetAll(PreviewList.Items.OfType<CandidateRow>().Where(r=>r.File.CanSelect),true);
        else review.SetAll(review.Rows,false);
    }
}
