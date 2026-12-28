using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LocalSweep;

public partial class HistoryPage : UserControl
{
    public HistoryPage()
    {
        InitializeComponent();
        Batches.Visibility=Visibility.Hidden;
    }

    internal ExecutionReport? Current => Batches.SelectedItem as ExecutionReport;
    internal ExecutionRow? Selected => Results.SelectedItem as ExecutionRow;
    // WPF tracks selected records by hash. Keep follow-up readings outside those records.
    private readonly Dictionary<ExecutionReport,DriveReading> readings=new(ReferenceEqualityComparer.Instance);
    internal string Outstanding()
    {
        var counts=Batches.Items.Cast<ExecutionReport>().Select(b=>b.Rows.Count(r=>r.CanRestore)).Where(n=>n>0).ToArray();
        return counts.Length>0 ? $"尚有 {counts.Length:N0} 批、{counts.Sum():N0} 項可嘗試復原。關閉後憑據失效，只能自行檢查 Windows 資源回收筒。" : "";
    }

    internal void Publish(ExecutionReport report)
    {
        Empty.Visibility=Visibility.Collapsed;
        Body.Visibility=Batches.Visibility=Visibility.Visible;
        Batches.Items.Insert(0,report);
        Batches.SelectedItem=report;
    }

    private void BatchChanged(object sender,SelectionChangedEventArgs e)
    {
        if (Current is not { } report) return;
        Notice.Text="";
        Results.ItemsSource=report.Rows;
        Results.SelectedIndex=-1;
        Results.Items.Refresh();
        int done=report.Count(report.Restoring ? Outcome.Restored : Outcome.Recycled);
        bool complete=done==report.Rows.Length;
        State.Text=report.Uncertain ? "已停止，請核對" : report.Canceled ? "已取消" :
            complete ? "全部完成" : done>0 ? "部分完成" : "未完成";
        State.Foreground=complete ? Brushes.Teal : Brushes.SaddleBrown;
        AmountTitle.Text=report.Restoring ? "已復原檔案大小" : "已移至資源回收筒";
        Amount.Text=Units.Format(report.Amount);
        Amount.ToolTip=$"{report.Amount:N0} 位元組";
        Drive.Text=report.Space.Drive+" 可用空間變化";
        Scope.Text="掃描範圍　"+report.Root;
        Scope.ToolTip=report.Root;
        Delta.Text=DriveReading.Change(report.Difference);
        Delta.ToolTip=report.Difference==null ? "無法讀取前後容量。" :
            $"作業前 {report.Before:N0} B　作業後 {report.After:N0} B";
        Measurements.Text=report.Space.Times;
        ShowLatest();
        var warning=Outstanding();
        Lifetime.Text=warning.Length>0 ? warning : "本次沒有可用的復原憑據。保存的紀錄僅供查閱。";
        Summary.Text=$"成功 {done:N0}　略過 {report.Count(Outcome.Skipped):N0}　失敗 {report.Count(Outcome.Failed):N0}　"+
            $"結果不明 {report.Count(Outcome.Unknown):N0}　未執行 {report.Count(Outcome.NotStarted):N0}";
        Rescan.Text=report.RescanNote+"　回收筒仍占空間，容量變化也包含其他程式的影響。";
        RefreshActions();
    }

    internal void Measured(ExecutionReport report,DriveReading reading)
    {
        readings[report]=reading;
        if (ReferenceEquals(Current,report)) ShowLatest();
    }

    private void ShowLatest()
    {
        Latest.Text=Current is {} report && readings.TryGetValue(report,out var reading)
            ? $"再量 {DriveReading.Reading(reading.After,reading.AfterUtc)}　較作業前 {DriveReading.Change(reading.Difference)}"
            : "";
        Latest.Visibility=Latest.Text.Length>0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RowChanged(object sender,SelectionChangedEventArgs e) => RefreshActions();

    private void RefreshActions()
    {
        if (Current==null) return;
        int count=Current.Rows.Count(r=>r.CanRestore);
        RestoreAll.IsEnabled=count>0;
        RestoreOne.IsEnabled=Selected?.CanRestore==true;
        RestoreAll.Content=$"復原整批 ({count:N0})…";
        Hint.Text=count>0 ? "選取一筆已回收的檔案，或復原這批尚未處理的項目。":
            Current.Restoring ? "請切換至原回收批次，查看其他可復原項目。" : "此批沒有可直接復原的項目。請至資源回收筒檢查。";
        RestoreOne.ToolTip=RestoreOne.IsEnabled ? "核對選取檔案的復原位置。" : "請先選取一筆仍有回收憑據的檔案。";
        RestoreAll.ToolTip=RestoreAll.IsEnabled ? "核對這批可復原項目的完整清單。" : Hint.Text;
    }
}
