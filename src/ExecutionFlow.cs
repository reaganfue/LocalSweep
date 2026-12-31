using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace LocalSweep;

public partial class MainWindow
{
    private bool executing;

    private async void MeasureAgain(object sender,RoutedEventArgs e)
    {
        if (!Available || current!=Page.History || recycleBin==null || !History.Remeasure.IsEnabled ||
            History.Current is not {} report) return;
        History.Remeasure.IsEnabled=false;
        History.Remeasure.Content="量測中…";
        try
        {
            long? after=await Task.Run(()=>DriveReading.Read(recycleBin,report.Root));
            History.Measured(report,report.Space with {After=after,AfterUtc=DateTime.UtcNow});
        }
        finally
        {
            History.Remeasure.IsEnabled=true;
            History.Remeasure.Content="再量一次";
        }
    }

    private async void ConfirmCleanup(object sender,RoutedEventArgs e)
    {
        if (review.LastSimulation is {} plan) await ConfirmPlan(plan,Simulation.StrategyIndex,Page.Simulation);
    }

    private bool ArchiveBlocksCleanup()
    {
        if (archive.Warning==null) return false;
        MessageBox.Show(this,archive.Warning,"無法清理");
        return true;
    }

    private bool ProtectedSelection(CleanupExecution order)
    {
        var excluded=CleanupExclusions(review,FilesView.DuplicatePaths,null);
        if (!order.Items.Any(item=>excluded.Matches(item.File.Path))) return false;
        MessageBox.Show(this,"清單包含已排除或比對過的重複檔案。請取消勾選這些項目並重新演練。重複檔須在空間分析中指定保留檔後個別核對。","清單需要重新核對");
        return true;
    }

    private async Task ConfirmPlan(CleanupPlan plan,int index,Page source)
    {
        if (!Available || current!=source || recycleBin==null || chosenRoot==null ||
            AnalysisBlocksChanges() || ArchiveBlocksCleanup()) return;
        var order=CleanupExecution.Prepare(review,chosenRoot,plan,index);
        if (order==null || ProtectedSelection(order)) return;
        bool quick=source==Page.Preview;
        if (new ConfirmWindow(order,quick ? plan : null){Owner=this}.ShowDialog()!=true) return;
        if (!Available || current!=source || chosenRoot!=order.Root || plan!=review.LastSimulation ||
            (!quick && index!=Simulation.StrategyIndex) || AnalysisBlocksChanges() || ArchiveBlocksCleanup() ||
            ProtectedSelection(order)) return;
        await Execute(order,recycleBin);
    }

    private async void ConfirmRestore(object sender,RoutedEventArgs e)
    {
        if (!Available || recycleBin==null || current!=Page.History ||
            History.Current is not { } report || AnalysisBlocksChanges()) return;
        bool single=sender==History.RestoreOne;
        var selected=History.Selected;
        if (single && selected?.CanRestore!=true) return;
        var order=CleanupExecution.Restore(report,single ? selected : null);
        if (order==null || new ConfirmWindow(order){Owner=this}.ShowDialog()!=true) return;
        if (!Available || current!=Page.History || report!=History.Current ||
            (single && selected!=History.Selected) || AnalysisBlocksChanges()) return;
        await Execute(order,recycleBin);
    }

    private void OpenRecycleBin(object sender,RoutedEventArgs e)
    {
        if (active!=null || current!=Page.History) return;
        try
        {
            using var process=Process.Start(new ProcessStartInfo("shell:RecycleBinFolder"){UseShellExecute=true});
            History.Notice.Text="";
        }
        catch (Exception) { History.Notice.Text="無法開啟資源回收筒。請從 Windows 桌面開啟。"; }
    }

    private async Task Execute(CleanupExecution order,IRecycleBin bin)
    {
        if (!Available || AnalysisBlocksChanges()) return;
        using var stop=new CancellationTokenSource();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,timeout.Token);
        active=stop;
        executing=true;
        BusyTitle.Text=order.Restoring ? "正在復原至原位置" : "正在移至資源回收筒";
        BusyProgress.IsIndeterminate=false;
        BusyProgress.Maximum=order.Items.Count;
        BusyProgress.Value=0;
        CancelScan.Content=order.Restoring ? "取消復原" : "取消清理";
        CancelScan.IsEnabled=true;
        elapsed.Restart();
        UpdateTime();
        timer.Start();
        ShowPage(Page.History);
        message=null;
        try
        {
            var progress=new Progress<int>(n=>
            {
                if (active!=stop || BusyProgress.IsIndeterminate) return;
                BusyProgress.Value=n;
                UpdateTime();
            });
            await Dispatcher.Yield(DispatcherPriority.Background);
            // Check the live plan on the dispatcher before handing off the immutable batch.
            if (AnalysisBlocksChanges() || (!order.Restoring && ArchiveBlocksCleanup())) return;
            Target.Text=order.Root;
            DeepMode.IsChecked=order.DeepScan;
            Target.CaretIndex=Target.Text.Length;
            var pending=order.RunAsync(bin,progress,linked.Token);
            FilesView.InvalidateResults();
            ResetResults();
            var report=await pending;
            report.RescanNote="舊掃描已失效，請重新掃描。";
            if (report.Uncertain)
                report.RescanNote="結果不明，請先核對原位置與回收筒。";
            else if (order.Items.Any(i=>i.Proof!=null))
                report.RescanNote="進階項目已逐筆核對。請回到原工具重新掃描。";
            else if (!linked.IsCancellationRequested)
            {
                BusyTitle.Text="正在重新掃描原範圍";
                BusyProgress.IsIndeterminate=true;
                CancelScan.Content="停止重掃";
                UpdateTime();
                try
                {
                    var refreshed=await scanner.ScanAsync(order.Root,linked.Token,order.DeepScan);
                    linked.Token.ThrowIfCancellationRequested();
                    chosenRoot=order.Root;
                    result=refreshed;
                    review.Reset(refreshed.Preview);
                    RefreshCategories();
                    message=ScanNotes(refreshed);
                    report.RescanNote=refreshed.Preview==null ? "候選重掃失敗，請重新掃描。" :
                        refreshed.Preview.ReadErrors!=0 || refreshed.Disk?.Status!="complete" ?
                            "僅部分重掃成功，請查閱掃描提示。" : "已重新掃描原範圍。";
                }
                catch (OperationCanceledException) { report.RescanNote="已停止重掃，原操作結果保留。"; }
                catch (Exception) { ResetResults(); report.RescanNote="重掃失敗，請重新掃描。"; }
            }
            if (timeout.IsCancellationRequested) report.RescanNote="已達 30 分鐘，停止後續作業。"+report.RescanNote;
            History.Publish(report);
            try { archive.Record(OperationEvent.From(report)); }
            catch(Exception ex) { History.Notice.Text="報告只保留在本次工作階段。"+ex.Message; }
            LoadDrives();
        }
        catch (Exception ex)
        {
            History.Notice.Text=$"操作未完整結束（0x{ex.HResult:X8}）。請先核對原路徑和資源回收筒，勿重複執行。";
        }
        finally
        {
            timer.Stop();
            elapsed.Stop();
            active=null;
            executing=false;
            ShowPage(Page.History);
        }
    }
}
