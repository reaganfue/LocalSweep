using System.Windows;

namespace LocalSweep;

public partial class FilesPage
{
    internal Func<DirectoryPreview,DirectoryQuery,long,CancellationToken,Task<DirectoryPreview.Frame?>> ReadPreview { get; set; }=
        (source,query,version,token)=>Task.Run(()=>source.Snapshot(query,version,token),token);
    private DirectoryPreview? preview;
    private CancellationTokenSource? previewLifetime,layerRequest;
    private Treemap.Entry[] layer=[];
    private int queryVersion;
    private bool resettingQuery;

    private DirectoryQuery Query=>new(DirectorySearch.Text,OnlyFolders.IsChecked==true,DirectorySort.SelectedIndex);

    private void BeginPreview(int scan,CancellationToken token)
    {
        preview=new();
        previewLifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        LivePane.Visibility=Visibility.Visible;
        ResultPanes.Visibility=Visibility.Collapsed;
        LiveStatus.Text="正在讀取本層，容量會隨掃描更新。";
        WatchPreview(preview,scan,previewLifetime.Token);
    }

    private void EndPreview()
    {
        if(preview==null) return;
        preview=null;
        previewLifetime?.Cancel();
        previewLifetime?.Dispose();
        previewLifetime=null;
        LiveList.ItemsSource=null;
        LiveStatus.Text="";
        LivePane.Visibility=Visibility.Collapsed;
        ResultPanes.Visibility=Visibility.Visible;
    }

    // At most one pending frame. Never enqueue per-file UI work or publish after the scan ended.
    private async void WatchPreview(DirectoryPreview source,int scan,CancellationToken token)
    {
        long seen=-1;
        int applied=-1;
        try
        {
            while(true)
            {
                await Task.Delay(200,token);
                if(source!=preview || scan!=generation || token.IsCancellationRequested) return;
                int version=queryVersion;
                var query=Query;
                var frame=await ReadPreview(source,query,version==applied ? seen : -1,token);
                if(source!=preview || scan!=generation || token.IsCancellationRequested) return;
                if(version!=queryVersion || frame==null) continue;
                seen=frame.Version;
                applied=version;
                LiveList.ItemsSource=frame.Rows;
                string count=frame.Matches==0 ? query.IsDefault ? "等待項目" : "目前沒有符合條件的項目"
                    : frame.Matches>frame.Rows.Length ? $"符合 {frame.Matches:N0} 項，顯示前 {frame.Rows.Length} 項"
                    : $"本層 {frame.Matches:N0} 項";
                string total=frame.Files==0 ? "尚未讀到檔案" : $"已讀 {frame.Files:N0} 個檔案，共 {Units.Format(frame.Bytes)}";
                LiveStatus.Text=$"暫時結果 · {total}　略過 {frame.Skipped:N0}，讀取失敗 {frame.Errors:N0}　{count}";
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
    }

    private void ResetDirectoryQuery()
    {
        resettingQuery=true;
        try
        {
            DirectorySearch.Clear();
            OnlyFolders.IsChecked=false;
            DirectorySort.SelectedIndex=0;
        }
        finally { resettingQuery=false; }
    }

    private void ClearDirectory(object sender,RoutedEventArgs e)
    {
        ResetDirectoryQuery();
        RefreshDirectory();
    }

    private async void RefreshDirectory()
    {
        if(resettingQuery) return;
        queryVersion++;
        layerRequest?.Cancel();
        layerRequest=null;
        if(preview!=null)
        {
            LiveList.ItemsSource=null;
            LiveStatus.Text="正在更新本層清單…";
            return;
        }
        var query=Query;
        if(query.IsDefault)
        {
            MapList.ItemsSource=layer;
            RefreshFileActions();
            MapHint.Text="面積代表檔案大小。點選資料夾進入下一層，點選檔案查看路徑。";
            return;
        }
        MapList.ItemsSource=null;
        MapHint.Text="正在整理本層清單…";
        var entries=layer;
        using var request=new CancellationTokenSource();
        layerRequest=request;
        RefreshFileActions();
        try
        {
            await Task.Delay(120,request.Token);
            var (rows,count)=await Task.Run(()=>query.Select(entries,x=>x.Item,request.Token),request.Token);
            if(layerRequest!=request || request.IsCancellationRequested) return;
            MapList.ItemsSource=rows;
            MapHint.Text=count==0 ? "本層沒有符合條件的項目。按「重設」查看全部。" :
                $"清單顯示 {count:N0} / {entries.Length:N0} 項。分布圖與總容量保留本層全部項目。";
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        finally
        {
            if(layerRequest==request)
            {
                layerRequest=null;
                RefreshFileActions();
            }
        }
    }
}
