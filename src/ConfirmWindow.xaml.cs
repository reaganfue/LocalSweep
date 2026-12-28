using System.Windows;

namespace LocalSweep;

public partial class ConfirmWindow : Window
{
    private readonly CleanupExecution batch;
    internal ConfirmWindow(CleanupExecution request)
    {
        batch=request;
        InitializeComponent();
        Viewport.Fit(this);
        bool undo=request.Restoring;
        Title=TitleText.Text=undo ? "確認復原至原位置" : "確認移至資源回收筒";
        Total.Text=Units.Format(request.Items.Sum(x=>x.File.Size));
        Description.Text=$"{request.Policy.Name}　·　共 {request.Items.Count:N0} 項　·　"+
            (undo ? "下列為原始路徑，復原前會再核對。" : "包含篩選隱藏的納入項目，執行前會逐檔核對。");
        Files.ItemsSource=request.Items;
        Warning.Text=undo ? "已存在同名檔案或原資料夾已變更時會略過。復原會清除目前勾選並切回原掃描範圍。取消只會停止後續操作。" :
            (request.Sensitive>0 ? $"含 {request.Sensitive:N0} 個建議保留的診斷檔。 " : "")+
            "移至回收筒仍可能占用空間。若 Windows 詢問永久刪除，請取消。取消不會復原已移動檔案。關閉程式後復原憑據失效，只能自行檢查資源回收筒。";
        Acknowledge.Content=undo ? "我已核對清單，同意將上述檔案復原至原位置。" : "我已核對清單，同意將上述檔案移至資源回收筒。";
        Accept.Content=undo ? "復原檔案" : "移至資源回收筒";
        if (request.ExtraCount>0)
        {
            ExtraConsent.Visibility=Visibility.Visible;
            var extra=request.Items.Where(i=>i.File.Rule.Access==RuleAccess.Confirm)
                .GroupBy(i=>i.File.Rule.Group).Select(group=>group.Key switch
                {
                    "開發專案" => $"專案快取 {group.Count():N0} 個，之後可能要連線重建",
                    "進階清理" => $"進階項目 {group.Count():N0} 筆，目錄將連同全部內容移動。請先停止建置及寫入",
                    "安裝檔" => $"安裝或下載檔 {group.Count():N0} 個，可能失去離線安裝或續傳能力",
                    _ => $"顯示卡快取 {group.Count():N0} 個，重新編譯可能造成短暫卡頓"
                });
            ExtraText.Text="我了解並同意回收以下項目。"+string.Join("。",extra)+"。";
            ExtraText.MaxWidth=470;
            Accept.ToolTip="請分別確認額外影響與本批檔案。";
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
