using System.Windows;

namespace LocalSweep;

public partial class ConfirmWindow : Window
{
    private readonly CleanupExecution batch;
    internal ConfirmWindow(CleanupExecution request)
    {
        batch=request;
        InitializeComponent();
        bool undo=request.Restoring;
        Title=TitleText.Text=undo ? "確認復原至原位置" : "確認移至資源回收筒";
        Total.Text=Units.Format(request.Items.Sum(x=>x.File.Size));
        Description.Text=$"{request.Policy.Name}　·　共 {request.Items.Count:N0} 個檔案　·　"+
            (undo ? "下列為原始路徑，復原前會再核對。" : "包含篩選隱藏的納入項目，執行前會逐檔核對。");
        Files.ItemsSource=request.Items;
        Warning.Text=undo ? "已存在同名檔案或原資料夾已變更時會略過。復原會清除目前勾選並切回原掃描範圍。取消只會停止後續操作。" :
            (request.Sensitive>0 ? $"含 {request.Sensitive:N0} 個建議保留的診斷檔。 " : "")+
            "這次會實際移動檔案，不一定增加可用空間。若 Windows 詢問是否永久刪除，請按取消。取消不會復原已回收的檔案。";
        Acknowledge.Content=undo ? "我已核對清單，同意將上述檔案復原至原位置。" : "我已核對清單，同意將上述檔案移至資源回收筒。";
        Accept.Content=undo ? "復原檔案" : "移至資源回收筒";
        if (request.ExtraCount>0)
        {
            ExtraConsent.Visibility=Visibility.Visible;
            ExtraText.Text=$"同意回收 {request.ExtraCount:N0} 個顯示卡快取。下次使用時可能因重新編譯而短暫卡頓。";
            Accept.ToolTip="請分別確認顯示卡快取的影響與本批檔案。";
        }
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Loaded+=(_,_)=>Decline.Focus();
    }

    private bool Ready => Acknowledge.IsChecked==true && (batch.ExtraCount==0 || ExtraConsent.IsChecked==true);

    private void ConsentChanged(object sender,RoutedEventArgs e) => Accept.IsEnabled=Ready;

    private void AcceptClick(object sender,RoutedEventArgs e)
    {
        if (!Ready) return;
        if (batch.ExtraCount>0) batch.ConfirmExtra();
        DialogResult=true;
    }
}
