using System.Windows;
using System.Windows.Threading;

namespace LocalSweep;

public partial class MainWindow
{
    private bool simulating;

    private async void RunDryRun(object sender, RoutedEventArgs e)
    {
        if (active!=null || OwnedWindows.Count!=0 || current!=Page.Simulation ||
            chosenRoot==null || result?.Preview==null || review.CurrentReview.Entries.Length==0) return;
        var request=review.PrepareDryRun(chosenRoot);
        using var stop=new CancellationTokenSource();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,timeout.Token);
        active=stop;
        simulating=true;
        BusyProgress.IsIndeterminate=false;
        BusyProgress.Maximum=2d*review.CurrentReview.Entries.Length;
        BusyProgress.Value=0;
        BusyTitle.Text="正在演練清理流程";
        CancelScan.Content="取消演練";
        CancelScan.IsEnabled=true;
        elapsed.Restart();
        UpdateTime();
        timer.Start();
        ShowPage(Page.Simulation);
        string? notice=null;
        try
        {
            var progress=new Progress<int>(value=>
            {
                if (active!=stop || linked.IsCancellationRequested) return;
                BusyProgress.Value=value;
                UpdateTime();
            });
            await Dispatcher.Yield(DispatcherPriority.Background);
            var report=await request.RunAsync(progress,linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (closing || active!=stop || chosenRoot==null || !review.TryPublish(report,chosenRoot,linked.Token))
                notice="清單已變動，請重新演練。";
        }
        catch (OperationCanceledException)
        {
            notice=stop.IsCancellationRequested ? "已取消演練。" : "演練逾時，請減少勾選後重試。";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or
            ArgumentException or OverflowException or NotSupportedException or System.Security.SecurityException)
        {
            notice="演練未完成，請檢查路徑與讀取權限後重試。";
        }
        finally
        {
            timer.Stop();
            elapsed.Stop();
            active=null;
            simulating=false;
            if (closing) Close();
            else
            {
                ShowPage(Page.Simulation);
                if (notice!=null) Simulation.ShowNotice(notice);
            }
        }
    }
}
