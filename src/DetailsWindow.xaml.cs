using System.Windows;

namespace LocalSweep;

public partial class DetailsWindow : Window
{
    private readonly ReviewModel review;
    private readonly CandidateRow row;

    public DetailsWindow(ReviewModel review, CandidateRow row, ReviewEntry? entry = null)
    {
        this.review = review;
        this.row = row;
        InitializeComponent();
        DataContext = row;
        if (entry != null)
        {
            VerificationNote.Visibility = Visibility.Visible;
            VerificationText.Text = $"{entry.Status}  ·  {entry.Explanation}";
            Height = Math.Min(Height+65,SystemParameters.WorkArea.Height);
            if (entry.Observation is { } observation)
            {
                OriginalValues.Visibility = Visibility.Collapsed;
                ObservedValues.Visibility = Visibility.Visible;
                ObservedValues.ShowValues(row.File,observation.Current,observation.Eligible,observation.Reason);
                Width = Math.Min(700,SystemParameters.WorkArea.Width);
                Height = Math.Min(718,SystemParameters.WorkArea.Height);
            }
        }
    }

    private void ExcludeClick(object sender, RoutedEventArgs e)
    {
        var error = review.Exclude(sender == ExcludeFile ? row.File.Path : row.Parent);
        if (error == null) DialogResult = true;
        else Feedback.Text = error;
    }
}
