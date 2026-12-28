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
        Height = Math.Min(Height,SystemParameters.WorkArea.Height);
        var file = row.File;
        var rule = file.Rule;
        AccessNote.Text = file.AccessText+"　·　"+(file.Hold ?? (rule.Access switch
        {
            RuleAccess.Recycle => "可加入清理複核。實際納入項目取決於策略和最後核對結果。",
            RuleAccess.Confirm => "清理前須另行確認。重新編譯著色器可能讓遊戲或應用程式短暫卡頓。",
            RuleAccess.AnalyzeOnly => "只統計占用空間，所有清理策略都會保留此檔案。",
            _ => "不開放勾選或清理。"
        }));
        RuleNote.Text = (rule.TopOnly ? "限下方目錄的第一層。" : "位於下方目錄或其子目錄。")+
            (rule.Prefix==null ? "" : $"檔名以 {rule.Prefix} 開頭。")+
            (rule.Extensions==null ? "" : $"符合 {string.Join("、",rule.Extensions)} 副檔名條件。");
        OwnerNote.Text = rule.Owners.Length==0 ? "" :
            $"相關程序須關閉後再重新掃描。檢查的程序包含 {rule.Owners.Replace("|","、")}。";
        OwnerNote.Visibility = rule.Owners.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        RuleKey.Text = rule.Group + (rule.Id.Length>0 ? $"  ·  {rule.Id}" : "");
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
