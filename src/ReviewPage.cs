using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LocalSweep;

public partial class MainWindow
{
    private ReviewSummary? displayed;
    private bool changingFilters, checking;

    private void ResetReview()
    {
        displayed = null;
        ReviewList.ItemsSource = null;
        ReviewCategory.ItemsSource = null;
        ClearFilters();
    }

    private void ShowReview()
    {
        var page = review.CurrentReview;
        bool verified = page.CompletedAt.HasValue;
        int count = page.Entries.Length;
        ReviewSize.Text = Units.Format(page.Total);
        ReviewCount.Text = $"已勾選  ·  {count:N0} 個";
        MatchedCount.Text = verified ? $"資料相符  ·  {page.MatchedCount:N0} 個" : "資料相符";
        AttentionCount.Text = verified ? $"需要注意  ·  {count-page.MatchedCount:N0} 個" : "需要注意";
        MatchedSize.Text = page.MatchedBytes is long size ? Units.Format(size) : "—";
        AttentionSize.Text = page.AttentionBytes is long attention ? Units.Format(attention) : "—";
        VerifyAll.IsEnabled = count > 0 && chosenRoot != null;
        VerifyAll.ToolTip = count == 0 ? "請先到清理預覽勾選檔案。" : $"核對全部 {count:N0} 個勾選項目，包含篩選後隱藏的檔案。";
        ReviewStatus.Text = page.CompletedAt is DateTime date
            ? $"核對完成  ·  {date.ToLocalTime():yyyy/MM/dd HH:mm:ss}。相符只代表屬性一致。"
            : count == 0 ? "勾選後可在此核對檔案狀態。"
            : "尚未核對。選項變更後需重新核對全部勾選項目。";
        ReviewState.IsEnabled = verified;
        ReviewState.ToolTip = verified ? "依核對狀態篩選" : "完成核對後即可依狀態篩選。";
        ToolTipService.SetShowOnDisabled(ReviewState,true);
        if (displayed != page)
        {
            changingFilters = true;
            try
            {
                var category = (ReviewCategory.SelectedItem as CategoryTotal)?.Category;
                displayed = page;
                ReviewCategory.ItemsSource = page.Categories;
                ReviewCategory.SelectedIndex = Math.Max(0,Array.FindIndex(page.Categories,c=>c.Category==category));
                if (!verified) ReviewState.SelectedIndex = 0;
            }
            finally { changingFilters = false; }
        }
        ApplyReviewFilters();
    }

    private void ReviewFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !changingFilters && current==Page.Review && active==null) ApplyReviewFilters();
    }

    private void ClearFilters()
    {
        changingFilters = true;
        try
        {
            ReviewSearch.Clear();
            ReviewCategory.SelectedIndex = ReviewCategory.Items.Count > 0 ? 0 : -1;
            ReviewState.SelectedIndex = ReviewSort.SelectedIndex = 0;
        }
        finally { changingFilters = false; }
    }

    private void ResetReviewFilters(object sender, RoutedEventArgs e)
    {
        ClearFilters();
        ApplyReviewFilters();
    }

    private void ApplyReviewFilters()
    {
        if (displayed == null) return;
        SearchHint.Visibility = VisibleIf(ReviewSearch.Text.Length==0);
        var category = (ReviewCategory.SelectedItem as CategoryTotal)?.Category;
        FileState? state = ReviewState.SelectedIndex > 0 ? (FileState)ReviewState.SelectedIndex : null;
        var rows = displayed.Filter(ReviewSearch.Text,category,state,(ReviewOrder)ReviewSort.SelectedIndex);
        ReviewList.ItemsSource = rows;
        ReviewEmpty.Visibility = VisibleIf(rows.Length==0);
        ReviewEmpty.Text = displayed.Entries.Length==0
            ? "還沒有勾選項目。請到「清理預覽」勾選檔案。"
            : "沒有符合篩選條件的項目。按「重設」顯示全部。";
        ReviewSubtotal.Text = $"目前顯示 {rows.Length:N0} / {displayed.Entries.Length:N0} 個  ·  小計 {Units.Format(rows.Sum(e=>e.Row.File.Size))}";
    }

    private void UnselectClick(object sender, RoutedEventArgs e)
    {
        if (active != null || sender is not Button {DataContext: ReviewEntry entry}) return;
        entry.Row.Chosen = false;
        ShowReview();
    }

    private async void VerifyClick(object sender, RoutedEventArgs e)
    {
        if (active != null || OwnedWindows.Count!=0 || chosenRoot==null || current!=Page.Review
            || review.CurrentReview.Entries.Length==0) return;
        var scope = chosenRoot;
        var request = review.BeginReview();
        var files = request.Entries.Select(e=>e.Row.File).ToArray();
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token,timeout.Token);
        active = stop;
        checking = true;
        CancelScan.Content = "取消核對";
        CancelScan.IsEnabled = true;
        BusyProgress.IsIndeterminate = false;
        BusyProgress.Maximum = files.Length;
        BusyProgress.Value = 0;
        BusyTitle.Text = "正在核對已勾選的檔案";
        elapsed.Restart();
        UpdateTime();
        timer.Start();
        ShowPage(Page.Review);
        string? notice = null;
        try
        {
            var progress = new Progress<int>(count =>
            {
                if (active != stop || linked.IsCancellationRequested) return;
                BusyProgress.Value = count;
                UpdateTime();
            });
            await Dispatcher.Yield(DispatcherPriority.Background);
            var results = await Revalidator.VerifyAsync(files,scope,progress,linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (active != stop || !review.TryComplete(request,results,linked.Token))
            {
                linked.Token.ThrowIfCancellationRequested();
                notice = "清單已變動，請重新核對。";
            }
        }
        catch (OperationCanceledException)
        {
            notice = timeout.IsCancellationRequested ? "核對已逾時，請縮小勾選範圍再試。" : "核對已取消。已保留勾選項目，可重新核對。";
        }
        finally
        {
            review.AbandonReview(request);
            timer.Stop();
            elapsed.Stop();
            checking = false;
            active = null;
            if (closing) Close();
            else
            {
                ShowPage(Page.Review);
                if (notice!=null) ReviewStatus.Text = notice;
            }
        }
    }
}
