using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace LocalSweep;

public partial class ArchiveWindow : Window
{
    private readonly LocalArchive archive;
    private readonly string[] exclusions;
    private readonly CancellationTokenSource closing=new();
    private OperationEvent[]? history;
    private UpgradeOffer? offer;
    internal Action<Window,object> SaveReport {get;init;}=SaveJson;
    internal Func<CancellationToken,Task<UpgradeOffer?>> CheckUpdates {get;init;}=UpgradeClient.CheckAsync;
    internal bool CloseApp {get;private set;}
    internal Func<string> BeforeExit {get;init;}=()=>"";
    internal ArchiveWindow(LocalArchive data,string[] current,bool enabled)
    {
        archive=data;
        exclusions=current;
        InitializeComponent();
        Viewport.Fit(this);
        VersionText.Text=$"LocalSweep {UpgradeClient.Current}　·　更新只傳送版本查詢，不上傳檔案或清單。";
        Remember.IsChecked=data.Options.SaveHistory;
        Persist.IsChecked=data.Options.HasSnapshot;
        ShowSnapshot();
        Automatic.IsChecked=data.Options.CheckUpdates;
        foreach(var folder in data.Options.Projects) Projects.Items.Add(folder);
        Notice.Text=data.Warning ?? "本機保存位置　"+data.Root;
        Save.IsEnabled=Remove.IsEnabled=Update.IsEnabled=enabled;
        if(!enabled) Save.ToolTip=Remove.ToolTip=Update.ToolTip="目前為唯讀模式。";
        Export.ToolTip="讀取紀錄後可匯出 JSON，內含完整路徑。";
        HistoryLimit.Text=CommandRouter.DefaultHistoryLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        HistoryLimit.TextChanged+=(_,_)=>FilterHistory();
        AllHistory.Checked+=(_,_)=>FilterHistory();
        AllHistory.Unchecked+=(_,_)=>FilterHistory();
        Loaded+=ReadHistory;
        Closed+=(_,_)=>{closing.Cancel();closing.Dispose();};
    }
    private void ShowSnapshot()
    {
        var difference=archive.Compare(exclusions);
        Snapshot.Text=difference.Description;
        Differences.Text=difference.Details;
        Changes.Visibility=difference.Dirty ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void ReadHistory(object sender,RoutedEventArgs args)
    {
        try
        {
            history=await Task.Run(archive.History);
            AllHistory.IsEnabled=true;
            FilterHistory();
        }
        catch(Exception ex){Export.ToolTip=Notice.Text=ex.Message;}
    }
    private void FilterHistory()
    {
        if(history==null) return;
        bool all=AllHistory.IsChecked==true;
        HistoryLimit.IsEnabled=!all;
        int count=history.Length;
        if(!all && !CommandRouter.TryHistoryLimit(HistoryLimit.Text,out count))
        {
            History.ItemsSource=null;
            HistoryCount.Text="";
            Export.IsEnabled=false;
            Detail.Text="請輸入 1 至 200 的整數，或勾選「全部」。";
            Export.ToolTip=Detail.Text;
            return;
        }
        var rows=all ? history : history.Take(count).ToArray();
        History.ItemsSource=rows;
        int unreadable=rows.Count(e=>e.Unreadable);
        HistoryCount.Text=$"{rows.Length-unreadable:N0} 次操作 · {rows.Sum(e=>e.Items.LongLength):N0} 項"+
            (unreadable>0 ? $" · 無法讀取 {unreadable:N0} 筆" : "");
        if(rows.Length>0) History.SelectedIndex=0;
        else Detail.Text="目前沒有紀錄。";
        Export.IsEnabled=true;
        Export.ToolTip=$"另存這 {rows.Length:N0} 筆紀錄的 JSON，內含完整路徑。";
    }
    private void ShowRecord(object sender,SelectionChangedEventArgs args)
    {
        ReviewOnly.Visibility=ResultSummary.Visibility=Visibility.Collapsed;
        ReviewOnly.IsChecked=false;
        ResultSummary.Text="";
        if(History.SelectedItem is not OperationEvent e) return;
        if(e.Operation is "回收" or "復原")
        {
            // Older archives store the displayed status, not a structured outcome.
            int done=0,skipped=0,failed=0,unknown=0,pending=0,other=0;
            foreach(var item in e.Items)
                switch(item.Status)
                {
                    case "已回收" or "已回收 · 已處理" when e.Operation=="回收":
                    case "已復原" when e.Operation=="復原": done++; break;
                    case "已略過": skipped++; break;
                    case "失敗": failed++; break;
                    case "結果不明": unknown++; break;
                    case "未執行": pending++; break;
                    default: other++; break;
                }
            ResultSummary.Text=$"成功 {done:N0}　略過 {skipped:N0}　失敗 {failed:N0}　結果不明 {unknown:N0}　未執行 {pending:N0}"+
                (other>0 ? $"　未分類 {other:N0}" : "");
            ReviewOnly.Visibility=ResultSummary.Visibility=Visibility.Visible;
        }
        ShowDetails(e);
    }
    private void FilterDetails(object sender,RoutedEventArgs args)
    {
        if(ReviewOnly.Visibility==Visibility.Visible && History.SelectedItem is OperationEvent e) ShowDetails(e);
    }
    private void ShowDetails(OperationEvent e)
    {
        var items=ReviewOnly.IsChecked==true
            ? e.Items.Where(i=>i.Status is "失敗" or "結果不明" or "未執行") : e.Items;
        var text=string.Join("\n\n",items.Select(i=>$"{i.Status}　{Units.Format(i.Bytes)}\n{i.Path}\n{i.Note}"));
        Detail.Text=e.Root+"\n"+e.Summary+"\n"+(text.Length==0 && ReviewOnly.IsChecked==true ? "沒有需核對的項目。" : text);
        Detail.ScrollToHome();
    }
    private void AddClick(object sender,RoutedEventArgs args)
    {
        var choose=new OpenFolderDialog();
        if(choose.ShowDialog(this)!=true) return;
        try
        {
            var path=Scanner.LocalDirectory(choose.FolderName);
            if(!Projects.Items.Cast<string>().Contains(path,StringComparer.OrdinalIgnoreCase)) Projects.Items.Add(path);
        }
        catch(Exception ex){Notice.Text=ex.Message;}
    }
    private void ForgetClick(object sender,RoutedEventArgs args)
    {
        if(Projects.SelectedIndex>=0) Projects.Items.RemoveAt(Projects.SelectedIndex);
    }
    private void SaveClick(object sender,RoutedEventArgs args)
    {
        if (!Save.IsEnabled) return;
        bool persist=Persist.IsChecked==true;
        if (!persist && archive.Options.HasSnapshot &&
            !Consent("儲存後會停止載入既有排除快照。下次開啟將不再排除這些位置，舊檔仍保留。確定停用？")) return;
        try
        {
            archive.Configure(new(Remember.IsChecked==true,Automatic.IsChecked==true,
                Projects.Items.Cast<string>().ToArray(),persist ? exclusions : []) {ExclusionSnapshot=persist});
            ShowSnapshot();
            Notice.Text=$"已儲存 {archive.Options.Projects.Length} 個專案位置。"+
                (persist ? $"已儲存 {exclusions.Length} 條排除路徑的快照。" : "排除清單僅留在記憶體。");
        }
        catch(Exception ex){ Notice.Text=ex.Message; }
    }
    internal static void SaveJson(Window owner,object content)
    {
        try
        {
            var picker=new SaveFileDialog{Filter="JSON|*.json",FileName=$"LocalSweep-{DateTime.Now:yyyyMMdd-HHmmss}.json",
                Title="另存 JSON（請指定新檔名）",OverwritePrompt=false,AddToRecent=false};
            if(picker.ShowDialog(owner)!=true) return;
            LocalArchive.Export(picker.FileName,content);
            MessageBox.Show(owner,"已匯出至 "+picker.FileName,"匯出完成");
        }
        catch(Exception ex){ MessageBox.Show(owner,"請使用新的檔名。"+ex.Message,"匯出失敗"); }
    }
    private void ExportClick(object sender,RoutedEventArgs args)
    {
        if(Export.IsEnabled && History.ItemsSource is OperationEvent[] rows) SaveReport(this,rows);
    }
    private void ExportRemoveClick(object sender,RoutedEventArgs args) =>
        SaveReport(this,CommandRouter.Envelope("remove",CommandRouter.RemovalInstructions()));
    private void ExportUpdateClick(object sender,RoutedEventArgs args)
    {
        if(ExportUpdate.IsEnabled) SaveReport(this,CommandRouter.Envelope("update",CommandRouter.UpdateReport(offer)));
    }
    private bool Consent(string text)=>MessageBox.Show(this,text,"請確認",MessageBoxButton.YesNo,
        MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void RemoveClick(object sender,RoutedEventArgs args)
    {
        if(!Remove.IsEnabled || !Consent(BeforeExit()+"交由 Windows 移除目前安裝的 LocalSweep？程式將關閉。已保存的個人紀錄將保留。")) return;
        try
        {
            var result=UpgradeClient.Remove(true);
            if(result==AppDispatch.Installer){CloseApp=true;Close();}
            else Notice.Text=result switch
            {
                AppDispatch.InstallerBusy=>InstallerGate.Busy,
                AppDispatch.InstallerUnknown=>InstallerGate.Unknown,
                _=>"未確認解除安裝，請從 Windows 檢查狀態。"
            };
        }
        catch(Exception ex){Notice.Text=ex.Message;}
    }
    private async void UpdateClick(object sender,RoutedEventArgs args)
    {
        if(!Update.IsEnabled) return;
        Update.IsEnabled=Remove.IsEnabled=ExportUpdate.IsEnabled=false;
        Download.Visibility=Visibility.Collapsed;
        offer=null;
        Notice.Text="查詢 GitHub 正式發行版本…";
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        stop.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var result=await CheckUpdates(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            offer=result;
            ExportUpdate.IsEnabled=true;
            if(offer==null){Notice.Text="未找到較新的正式版本。可匯出本次查詢結果。";return;}
            Notice.Text=$"找到版本 {offer.Version}，尚未下載。可先匯出更新資訊，核對版本、下載位置及 SHA-256 摘要。";
            Download.Visibility=Visibility.Visible;
        }
        catch(OperationCanceledException){Notice.Text="查詢已取消或逾時。請重新檢查更新。";}
        catch(Exception ex){Notice.Text="無法確認更新結果。"+ex.Message;}
        finally {Update.IsEnabled=Remove.IsEnabled=true;}
    }
    private async void DownloadClick(object sender,RoutedEventArgs args)
    {
        if(!Update.IsEnabled || !IsVisible || offer is not {} selected ||
            !Consent($"下載 LocalSweep {selected.Version} 安裝版（{Units.Format(selected.Size)}）並核對？\n{selected.Link}")) return;
        Update.IsEnabled=Remove.IsEnabled=Download.IsEnabled=false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        stop.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            Notice.Text="下載及核對安裝包…關窗可取消。";
            string local=await UpgradeClient.DownloadAsync(selected,stop.Token);
            Notice.Text="下載完成，尚未安裝。"+local;
            if(!IsVisible || !Consent(BeforeExit()+$"已比對 GitHub 摘要與產品版本。請確認信任此發行者。雜湊無法取代程式碼簽章。\nSHA-256　{selected.Sha256}\n{local}\n\n交給 Windows 安裝？可攜版會保留。程式將關閉，請在安裝完成後從 Program Files 開啟並核對版本 {selected.Version}。")) return;
            UpgradeClient.Install(local,selected,true);
            CloseApp=true;
            Close();
        }
        catch(OperationCanceledException){Notice.Text="下載已取消或逾時。";}
        catch(Exception ex){Notice.Text="無法確認更新結果。"+ex.Message;}
        finally {Update.IsEnabled=Remove.IsEnabled=Download.IsEnabled=true;}
    }
}
