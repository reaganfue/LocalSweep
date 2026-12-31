using System.Windows;
using System.Windows.Controls;

namespace LocalSweep;

public partial class FilesPage
{
    private readonly Dictionary<string,Treemap.Entry> marked=new(StringComparer.Ordinal);

    private void MarkMap(object sender,RoutedEventArgs e)
    {
        if(sender is not CheckBox {DataContext:Treemap.Entry entry} box) return;
        actionMessage=null;
        if(active==null && MapPane.IsVisible)
        {
            if(box.IsChecked!=true) marked.Remove(entry.Item.Path);
            else if(marked.Count>=BatchLimit) actionMessage=$"一次最多勾選 {BatchLimit} 項，請先清除部分勾選。";
            else marked[entry.Item.Path]=entry;
        }
        entry.Marked=marked.ContainsKey(entry.Item.Path);
        box.SetCurrentValue(CheckBox.IsCheckedProperty,(bool?)entry.Marked);
        RefreshActions();
    }

    private void ClearMap(object sender,RoutedEventArgs e)
    {
        if(active!=null) return;
        marked.Clear();
        foreach(var entry in layer) entry.Marked=false;
        MapList.Items.Refresh();
        actionMessage=null;
        RefreshActions();
    }

    internal async Task<AnalysisBatch?> PrepareBatchAsync(Exclusions exclusions)
    {
        if(active!=null || filtering!=null || inventory is not {} snapshot ||
            !ReviewBatch.IsEnabled || !ReviewBatch.IsVisible || CanStart?.Invoke()==false) return null;
        bool map=MapPane.IsVisible;
        if(map && layerRequest!=null) return null;
        var choices=map ? marked.Values.Select(r=>new AnalysisBatch.Choice(r.Item,r.Source)).ToArray() :
            LargeList.SelectedItems.Cast<IndexedFile>().Select(f=>new AnalysisBatch.Choice(
                new Usage(f.Path,f.Size,false,"complete",snapshot.Bytes),f)).ToArray();
        if(choices.Length is 0 or >BatchLimit || (!map && !LargePane.IsVisible)) return null;
        var visible=MapList.ItemsSource as Treemap.Entry[];
        var duplicates=duplicatePaths;
        var currentExclusions=excluded;
        var combined=exclusions.Copy();
        combined.Include(currentExclusions);
        int version=generation;
        using var request=new CancellationTokenSource();
        active=request;
        handlingFiles=true;
        actionMessage="正在核對所選項目及資料夾內容，可按取消。";
        ActivityChanged?.Invoke("·核對");
        RefreshActions();
        try
        {
            var result=await Task.Run(()=>
            {
                int hidden=0;
                if(map)
                {
                    var paths=choices.Select(c=>c.Row.Path).ToHashSet(StringComparer.Ordinal);
                    foreach(var entry in visible ?? [])
                    {
                        request.Token.ThrowIfCancellationRequested();
                        if(paths.Remove(entry.Item.Path) && paths.Count==0) break;
                    }
                    hidden=paths.Count;
                }
                return AnalysisBatch.Prepare(snapshot,choices,hidden,combined,duplicates,request.Token);
            },request.Token);
            if(version!=generation || inventory!=snapshot || excluded!=currentExclusions || request.IsCancellationRequested || !IsVisible) return null;
            return result;
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { return null; }
        finally
        {
            handlingFiles=false;
            active=null;
            actionMessage=request.IsCancellationRequested ? "已取消核對，未移動任何項目。" : null;
            ActivityChanged?.Invoke("");
            RefreshActions();
        }
    }
}
