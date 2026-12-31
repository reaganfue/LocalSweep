using System.IO;

namespace LocalSweep;

internal sealed record AnalysisBatch(ScopeProof[] Included,AnalysisBatch.Skip[] Skipped,int Hidden)
{
    internal sealed record Skip(Usage File,string Reason);
    internal sealed record Choice(Usage Row,IndexedFile? Source);

    internal static AnalysisBatch Prepare(FileInventory inventory,Choice[] selection,int hidden,
        Exclusions excluded,HashSet<string> duplicates,CancellationToken token)
    {
        if(selection.Length is 0 or >FilesPage.BatchLimit ||
            selection.Select(x=>x.Row.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selection.Length)
            throw new IOException("請移除同名項目或減少選取數量後再試。");
        var files=new HashSet<IndexedFile>(ReferenceEqualityComparer.Instance);
        foreach(var choice in selection)
            if(!choice.Row.IsDir && choice.Source!=null) files.Add(choice.Source);
        var originals=new HashSet<IndexedFile>(ReferenceEqualityComparer.Instance);
        foreach(var item in inventory.Files)
        {
            token.ThrowIfCancellationRequested();
            if(files.Count==0) break;
            if(files.Remove(item)) originals.Add(item);
        }
        var included=new List<ScopeProof>();
        var skipped=new List<Skip>();
        // Determine coverage before rejecting anything. An invalid parent must never release a child.
        var parents=selection.Where(c=>c.Row.IsDir).Select(c=>c.Row.Path).ToArray();
        foreach(var (row,source) in selection)
        {
            token.ThrowIfCancellationRequested();
            string path=row.Path;
            void SkipRow(string reason)=>skipped.Add(new(row,reason));
            if(parents.Any(parent=>parent!=path && Scanner.Within(path,parent)))
                SkipRow("已勾選上層資料夾，不另處理。");
            else if(row.Status!="complete" || source==null || source.Path!=path ||
                (row.IsDir ? !inventory.OwnsFolder(source) : !originals.Contains(source)))
                SkipRow("未完整掃描或缺少原始身分，請重新掃描。");
            else if(excluded.Matches(path) || row.IsDir && excluded.ContainsDescendant(path))
                SkipRow("已排除或內含排除項目。");
            else if(duplicates.Contains(path) || row.IsDir && duplicates.Any(p=>Scanner.Within(p,path)))
                SkipRow("涉及已比對的重複檔，請至「重複檔案」指定保留檔。");
            else
            {
                try
                {
                    var spec=row.IsDir ? new TargetSpec(path,"個人資料夾","將連同所有內容移動，可能包含唯一副本。",
                        true,()=>FileIdentity.Read(path,directory:true)==source.Identity,ReviewKind.Analysis) :
                        MainWindow.AnalyzeTarget(source);
                    var proof=ScopeProof.Capture(spec,excluded,token);
                    if(proof.File.Size!=row.Size || !proof.MatchesInventory(inventory,source,token))
                        SkipRow("掃描後內容已變更，請重新掃描。");
                    else included.Add(proof);
                }
                catch(Exception ex) when(FileInventory.ReadFailure(ex)) { SkipRow(ex.Message); }
            }
        }
        return new(included.ToArray(),skipped.ToArray(),hidden);
    }
}
