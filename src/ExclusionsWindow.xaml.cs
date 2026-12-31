using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LocalSweep;

public partial class ExclusionsWindow : Window
{
    private readonly ReviewModel review;
    private readonly LocalArchive archive;

    public ExclusionsWindow(ReviewModel review) : this(review,new LocalArchive()) { }
    internal ExclusionsWindow(ReviewModel review,LocalArchive archive)
    {
        this.archive=archive;
        this.review = review;
        InitializeComponent();
        Viewport.Fit(this);
        Refresh(@"例如 C:\Temp\Logs 或 C:\Work\*\log?.txt。依文字比對，不檢查檔案是否存在。");
    }

    private void Refresh(string message)
    {
        var difference=archive.Compare(review.ExcludedPaths);
        Snapshot.Text=difference.Description;
        Changes.Visibility=difference.Dirty ? Visibility.Visible : Visibility.Collapsed;
        Differences.Text=difference.Details;
        Entries.ItemsSource = review.ExcludedPaths;
        Empty.Visibility = Entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RestorePath.IsEnabled = false;
        Summary.Text = $"{Entries.Items.Count:N0} 條路徑  ·  已排除 {review.Hidden:N0} 個候選";
        Feedback.Foreground = (Brush)FindResource("Muted");
        Feedback.Text = message;
    }

    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddClick(sender,e);
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var error = review.ExcludeRule(PathInput.Text);
        if (error == null)
        {
            PathInput.Clear();
            Refresh("已加入排除清單。重新掃描時仍會套用。");
        }
        else
        {
            Feedback.Foreground = Brushes.Firebrick;
            Feedback.Text = error;
        }
        PathInput.Focus();
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e) =>
        RestorePath.IsEnabled = Entries.SelectedItem != null;

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is string path && review.Restore(path))
            Refresh("已解除這條排除。其他排除仍然有效，恢復的項目不會自動勾選。");
    }
}
