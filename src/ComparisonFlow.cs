using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace LocalSweep;

public partial class MainWindow
{
    private bool comparing;

    private async void CompareClick(object sender, RoutedEventArgs e)
    {
        if (active!=null || OwnedWindows.Count!=0 || chosenRoot==null || result?.Preview==null) return;
        var original=result;
        var previous=review.Capture(chosenRoot,original.Preview);
        using var stop=new CancellationTokenSource();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var token=deadline.Token;
        active=stop;
        comparing=true;
        string feedback="已取消比較，保留上次掃描與勾選。";
        bool applied=false;

        bool IsCurrent() => !closing && active==stop && original==result && chosenRoot==previous.Root &&
            review.CurrentReview==previous.Selection;
        void BeginStep(string title)
        {
            deadline.CancelAfter(TimeSpan.FromMinutes(30));
            BusyTitle.Text=title;
            BusyProgress.IsIndeterminate=true;
            CancelScan.Content="取消比較";
            CancelScan.IsEnabled=true;
            elapsed.Restart();
            UpdateTime();
            timer.Start();
            ShowPage(current);
        }

        try
        {
            BeginStep("正在重新掃描相同範圍");
            await Dispatcher.Yield(DispatcherPriority.Background);
            var batch=await scanner.ScanAsync(previous.Root,token,previous.Source.Deep);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            if (batch.Preview is not { } next)
            {
                feedback="無法取得本次候選，已保留上次掃描。請檢查權限後重試。";
                return;
            }

            BusyTitle.Text="正在比對前後兩次候選";
            var comparison=await Task.Run(()=>ScanComparison.Compare(previous,next,token),token);
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            timer.Stop();
            elapsed.Stop();

            var dialog=new ComparisonWindow(comparison,batch.DiskError!=null || batch.Disk?.Status!="complete") {Owner=this};
            if (dialog.ShowDialog()!=true || !comparison.CanApply)
            {
                if (!comparison.CanApply) feedback="比較不完整，已保留上次掃描與勾選。請確認路徑與權限後重試。";
                return;
            }
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            bool keep=dialog.Keep;
            BeginStep(keep ? "正在複查要保留的勾選" : "正在準備新清單");
            var prepared=await Task.Run(()=>
            {
                if (Scanner.LocalDirectory(previous.Root)!=previous.Root) return null;
                return comparison.Prepare(keep,token);
            },token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent() || prepared==null || !review.TryApply(prepared,previous.Root,token))
            {
                feedback="無法確認最新狀態，已保留上次掃描與勾選。請再試一次。";
                return;
            }

            result=batch;
            DeepMode.IsChecked=previous.Source.Deep;
            applied=true;
            ResetReview();
            PreviewList.ItemsSource=null;
            UsageList.ItemsSource=null;
            Categories.SelectedIndex=0;
            RefreshCategories();
            large=false;
            current=keep && prepared.Count>0 && current==Page.Review ? Page.Review : Page.Preview;
            int lost=comparison.KeepCount-prepared.Count;
            feedback=keep
                ? $"已保留 {prepared.Count:N0} 個勾選，請重新核對。" +
                    (lost>0 ? $" 另有 {lost:N0} 個項目狀態變動，未保留。" : "")
                : "已套用本次掃描，請重新勾選。";
        }
        catch (OperationCanceledException)
        {
            if (!stop.IsCancellationRequested) feedback="比較已逾時，保留上次掃描與勾選。請重試。";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            NotSupportedException or Win32Exception or System.Security.SecurityException)
        {
            feedback="無法完成比較，已保留上次掃描與勾選。請確認資料夾和讀取權限。";
        }
        finally
        {
            timer.Stop();
            elapsed.Stop();
            comparing=false;
            active=null;
            if (closing) Close();
            else
            {
                message=(feedback+" "+ScanNotes(result!)).Trim();
                ShowPage(current);
                if (current==Page.Review)
                    ReviewStatus.Text=feedback+(!applied && previous.Selection.CompletedAt!=null ? " 仍顯示上次核對結果。" : "");
            }
        }
    }
}
