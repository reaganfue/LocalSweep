using System.IO;
using System.Windows;

namespace LocalSweep;

public partial class MainWindow
{
    private readonly LocalArchive archive=new();
    private bool Available=>active==null && OwnedWindows.Count==0 && IsVisible;

    private void LoadPreferences()
    {
        archive.Load();
        foreach(string path in archive.Options.Exclusions)
            if(review.ExcludeRule(path) is string error) throw new InvalidDataException(error);
        if(archive.Warning!=null){message=archive.Warning;ShowPage(current);}
        if(archive.Options.CheckUpdates) Loaded+=CheckVersion;
    }
    private async void CheckVersion(object sender,RoutedEventArgs args)
    {
        Loaded-=CheckVersion;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        string? note=null;
        try
        {
            if(await UpgradeClient.CheckAsync(timeout.Token) is {} offer)
                note=$"已推出 {offer.Version}，請在「紀錄與設定」確認是否更新。";
        }
        catch {note="目前無法確認更新，稍後可從「紀錄與設定」重試。";}
        if(note!=null && Available && current==Page.Home && message==null){message=note;ShowPage(current);}
    }

    // A comparison belongs to this scan only. Other cleanup routes must not
    // turn a group member back into an ordinary item without a pair check.
    internal static Exclusions CleanupExclusions(ReviewModel model,IEnumerable<string> members,string? reviewed)
    {
        var excluded=model.CopyExclusions();
        foreach(var path in members)
            if(!string.Equals(path,reviewed,StringComparison.OrdinalIgnoreCase)) excluded.Add(path);
        return excluded;
    }

    private async Task OpenExtended(TargetSpec[]? items=null,int mode=0,string? path=null)
    {
        if(!Available || AnalysisBlocksChanges()) return;
        bool pairs=false;
        if(items is {Length:>0} && items.Any(item=>item.Kind==ReviewKind.Analysis))
        {
            // Rebuild capabilities from the current group and keeper, never trust a supplied delegate.
            if(items.Length>FilesPage.BatchLimit) return;
            var checkedItems=new List<TargetSpec>();
            foreach(var item in items)
            {
                if(item.Kind!=ReviewKind.Analysis) return;
                if(FilesView.TryReviewedPath(item.Path,out var paired))
                {
                    if(item.Directory || paired is not { Directory:false,VerifyPair:not null }) return;
                    checkedItems.Add(paired);
                }
                else if(items.Length>1 || item.VerifyPair!=null) return;
            }
            pairs=checkedItems.Count==items.Length;
            if(pairs) items=checkedItems.ToArray();
        }
        // Fixed, file-only pairs cannot enumerate a parent or another group. Keep all user exclusions.
        // Ordinary tools still need every known duplicate in their exclusion snapshot.
        var protectedPaths=pairs ? review.CopyExclusions() : CleanupExclusions(review,FilesView.DuplicatePaths,null);
        var dialog=new ExtendedWindow(recycleBin!=null && archive.Warning==null,protectedPaths,
            path ?? (Target.Text.Length<=3 ? "" : Target.Text),path==null ? archive.Options.Projects : [],items,mode)
        {
            Owner=this,
            SystemSession=recycleBin is WindowsRecycleBin && archive.Warning==null && items==null ?
                SystemCleanupSession.Current : null,
            InvalidateSystem=InvalidateSystemResults
        };
        if(dialog.ShowDialog()==true && dialog.Order is {} order && Available && recycleBin!=null && archive.Warning==null)
        {
            if(AnalysisBlocksChanges()) return;
            await Execute(order,recycleBin);
        }
    }

    internal void InvalidateSystemResults(string notice)
    {
        // The elevated helper owns the Shell receipt. Do not manufacture a
        // restorable history row or keep a usable pre-operation scan.
        FilesView.InvalidateResults();
        ResetResults();
        RecentResult.Text="";
        RecentResult.ToolTip=null;
        message=notice;
        ShowPage(Page.Home);
    }

    private void Remember(string action,IEnumerable<EventItem> items)
    {
        var events=items.ToArray();
        if(events.Length==0) return;
        try {archive.Record(new(DateTime.UtcNow,action,"本機",events));}
        catch(Exception ex){MessageBox.Show(this,"紀錄僅留在本次使用期間。"+ex.Message);}
    }

    private async void AdvancedClick(object sender,RoutedEventArgs e)
    {
        if(!Available || AnalysisBlocksChanges()) return;
        var dialog=new AdvancedAppsWindow(recycleBin is WindowsRecycleBin && archive.Warning==null)
        {
            Owner=this,SizeExclusions=archive.Warning==null ? review.CopyExclusions() : null
        };
        bool residue=dialog.ShowDialog()==true;
        Remember("解除安裝",dialog.CompletedResults.Select(r=>new EventItem("",0,"解除安裝",r)));
        if(current==Page.Apps) AppsView.Activate();
        if(residue && dialog.SelectedResidues.Count>0)
            await OpenExtended(dialog.SelectedResidues.Select(item=>new TargetSpec(item.Path,"安裝殘留",
                item.Name+"　可能含自訂資料，請檢查後再處理。",true,item.StillValid,ReviewKind.Residue)).ToArray());
    }
    private async void ReviewUsage(object sender,RoutedEventArgs e)
    {
        if(!Available || AnalysisBlocksChanges()) return;
        try
        {
            if(current==Page.Files && sender==FilesView.ReviewBatch)
            {
                if(recycleBin==null || ArchiveBlocksCleanup()) return;
                var batch=await FilesView.PrepareBatchAsync(review.CopyExclusions());
                if(batch==null || !Available || current!=Page.Files || AnalysisBlocksChanges()) return;
                if(batch.Included.Length==0)
                {
                    MessageBox.Show(this,string.Join("\n",batch.Skipped.GroupBy(s=>s.Reason)
                        .Select(group=>$"{group.Count():N0} 項　{group.Key}")),"沒有可回收的項目");
                    return;
                }
                var order=CleanupExecution.Reviewed(batch.Included);
                var dialog=new ConfirmWindow(order){Owner=this};
                dialog.Description.Text=$"納入 {batch.Included.Length:N0} 項　略過 {batch.Skipped.Length:N0} 項　"+
                    $"所選含其他層或篩選隱藏 {batch.Hidden:N0} 項。請確認已保留需要的檔案。";
                if(batch.Skipped.Length>0)
                {
                    dialog.Skipped.Header=$"查看略過的 {batch.Skipped.Length:N0} 項與原因";
                    dialog.SkippedFiles.ItemsSource=batch.Skipped;
                    dialog.Skipped.Visibility=Visibility.Visible;
                }
                if(dialog.ShowDialog()==true && Available && current==Page.Files && !AnalysisBlocksChanges() &&
                    !ArchiveBlocksCleanup()) await Execute(order,recycleBin);
                return;
            }
            if(current==Page.Files && sender==FilesView.ReviewCopies)
            {
                if(FilesView.ReviewedCopies is {Length:>0} copies) await OpenExtended(copies);
                return;
            }
            TargetSpec? spec=null;
            if(current==Page.Files) spec=FilesView.ReviewedTarget;
            if(current==Page.Analysis && UsageList.SelectedItem is Usage row && row.Status=="complete" &&
                !FilesView.TryReviewedPath(row.Path,out spec))
            {
                if(!row.IsDir && FileIdentity.Inspect(row.Path) is {} file && file.Size==row.Size)
                    spec=AnalyzeTarget(file);
                if(row.IsDir && FileIdentity.Read(row.Path,directory:true) is {} id)
                    spec=new(row.Path,"個人目錄","將移動全部子項目。目錄可能含唯一副本。",true,
                        ()=>FileIdentity.Read(row.Path,directory:true)==id,ReviewKind.Analysis);
            }
            if(spec==null){MessageBox.Show(this,"請選取已完整掃描且可處理的項目。重複檔案須先指定保留檔，保留檔及其上層目錄不能移動。","核對所選");return;}
            await OpenExtended([spec]);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"無法核對所選項目");}
    }
    internal static TargetSpec AnalyzeTarget(IndexedFile file)=>new(file.Path,"個人檔案",
        "此檔由你手動指定，可能是唯一副本。僅限個人資料夾，排除應用程式與受保護位置。",false,
        ()=>FileIdentity.Inspect(file.Path)==file,ReviewKind.Analysis);

    private async void ToolClick(object sender,RoutedEventArgs e)
    {
        if(!Available || (sender!=NavStatus && AnalysisBlocksChanges())) return;
        try
        {
            if(sender==NavExtended) await OpenExtended();
            else if(sender==ProjectTool) await OpenExtended(mode:1);
            else if(sender==InstallerTool) await OpenExtended(mode:2);
            else if(sender==NavStatus) new StatusWindow{Owner=this}.ShowDialog();
            else if(sender==NavMaintenance)
            {
                var view=new MaintenanceWindow(recycleBin is WindowsRecycleBin)
                {
                    Owner=this, CacheExclusions=archive.Warning==null ? review.CopyExclusions() : null
                };
                view.ShowDialog();
                Remember("系統維護",view.CompletedResults.Select(r=>new EventItem(r.Id,0,r.State,r.Detail)));
            }
            else if(sender==NavArchive)
            {
                var settings=new ArchiveWindow(archive,review.ExcludedPaths,recycleBin is WindowsRecycleBin)
                    {Owner=this,BeforeExit=ExitWarning};
                settings.ShowDialog();
                if(settings.CloseApp) {exitApproved=true;Close();}
                else if(message!=null && archive.Warning==null && message.StartsWith("無法載入儲存")) {message=null;ShowPage(current);}
            }
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"無法開啟工具");}
    }

    internal async void OpenCommand(string command,string? path)
    {
        switch(command)
        {
            case "purge": case "installer": case "clean":
                await OpenExtended(null,command=="purge" ? 1 : command=="installer" ? 2 : 0,path); break;
            case "uninstall": AdvancedClick(this,new RoutedEventArgs());break;
            case "optimize": ToolClick(NavMaintenance,new RoutedEventArgs()); break;
            case "status": ToolClick(NavStatus,new RoutedEventArgs());break;
            case "analyze": if(path!=null) Target.Text=path; Start(Target.Text);break;
            case "whitelist": ManageClick(this,new RoutedEventArgs());break;
            default: ToolClick(NavArchive,new RoutedEventArgs());break;
        }
    }
}
