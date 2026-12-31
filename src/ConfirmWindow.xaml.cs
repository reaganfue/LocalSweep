using System.Windows;

namespace LocalSweep;

public partial class ConfirmWindow : Window
{
    private readonly CleanupExecution batch;
    private readonly bool quick;
    internal ConfirmWindow(CleanupExecution request,CleanupPlan? quickPlan=null)
    {
        batch=request;
        InitializeComponent();
        Viewport.Fit(this);
        bool undo=request.Restoring;
        quick=quickPlan!=null && !undo;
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
                    "進階清理" => ScopeDescription(group),
                    "安裝檔" => $"安裝或下載檔 {group.Count():N0} 個，可能失去離線安裝或續傳能力",
                    _ => $"顯示卡快取 {group.Count():N0} 個，重新編譯可能造成短暫卡頓"
                });
            ExtraText.Text="我了解並同意回收以下項目。"+string.Join("。",extra)+"。";
            ExtraText.MaxWidth=470;
            Accept.ToolTip="請分別確認額外影響與本批檔案。";
        }
        if (quickPlan!=null && !undo) ShowQuickPlan(quickPlan);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Loaded+=(_,_)=>Decline.Focus();
    }

    private static string ScopeDescription(IEnumerable<WorkItem> items)
    {
        int folders=items.Count(item=>item.Proof?.Folder==true);
        int files=items.Count()-folders;
        if(folders==0) return $"{files:N0} 個檔案，請先確認已停止寫入";
        string prefix=files==0 ? "" : $"{files:N0} 個檔案及 ";
        return $"{prefix}{folders:N0} 個資料夾，資料夾會連同全部內容移動。請先停止建置及寫入";
    }

    private void ShowQuickPlan(CleanupPlan plan)
    {
        var selected=plan.Options.Single(o=>o.Policy==batch.Policy);
        var standard=plan.Options.Single(o=>o.Policy==CleanupPolicy.Standard);
        bool deep=batch.Policy==CleanupPolicy.Deep;
        var skipped=plan.Rows.Select(item=>new SimulationRow(item,selected)).Where(row=>!row.Included).ToArray();
        Description.Text=$"已核對全部 {plan.Rows.Length:N0} 項（含篩選隱藏項目） · 回收 {selected.Count:N0} 項 · 略過 {skipped.Length:N0} 項（{Units.Format(plan.Total-selected.Bytes)}）\n"+
            $"{batch.Policy.Name}：建立及修改都須超過 {batch.Policy.Days} 天，個別規則較嚴時依其限制。";
        if (skipped.Length>0)
        {
            Skipped.Header=$"查看略過的 {skipped.Length:N0} 項與原因";
            SkippedFiles.ItemsSource=skipped;
            Skipped.Visibility=Visibility.Visible;
        }
        if (deep)
        {
            var additions=plan.Rows.Where(row=>row.SkipReason(standard.Policy,standard.Cutoff)!=null)
                .Select(row=>row.File.Path).ToHashSet(StringComparer.Ordinal);
            Files.ItemsSource=batch.Items.Select(item=>additions.Contains(item.File.Path)
                ? item with {ImpactNote="僅深度清理納入　·　"+item.ImpactNote} : item).ToArray();
            Warning.Text=$"深度清理比標準清理多納入 {selected.Count-standard.Count:N0} 項（{Units.Format(selected.Bytes-standard.Bytes)}）。"+
                Warning.Text;
        }
        Acknowledge.Visibility=Visibility.Collapsed;
        Accept.Content=deep ? "確認回收（深度清理）" : "確認回收";
        Accept.ToolTip=batch.ExtraCount>0 ? "請先確認額外影響。" : "確認將清單所列的納入項目移至資源回收筒。";
        Accept.IsEnabled=Ready;
    }

    private bool Ready => (quick || Acknowledge.IsChecked==true) && (batch.ExtraCount==0 || ExtraConsent.IsChecked==true);

    private void ConsentChanged(object sender,RoutedEventArgs e) => Accept.IsEnabled=Ready;

    private void AcceptClick(object sender,RoutedEventArgs e)
    {
        if (!Ready) return;
        if (batch.ExtraCount>0) batch.ConfirmExtra();
        DialogResult=true;
    }
}
