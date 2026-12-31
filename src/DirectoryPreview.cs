using System.IO;

namespace LocalSweep;

// The map and its preview use the same name and ordering rules, independent of tile area.
internal readonly record struct DirectoryQuery(string Text,bool FoldersOnly,int Sort)
{
    internal bool IsDefault=>Text.Length==0 && !FoldersOnly && Sort==0;

    internal (T[] Rows,int Matches) Select<T>(T[] source,Func<T,Usage> item,CancellationToken token,int limit=int.MaxValue)
    {
        token.ThrowIfCancellationRequested();
        int matches=0;
        var query=this;
        var filtered=source.Where(row=>
        {
            token.ThrowIfCancellationRequested();
            var value=item(row);
            if(query.FoldersOnly && !value.IsDir || !Path.GetFileName(value.Path.AsSpan())
                .Contains(query.Text.AsSpan(),StringComparison.OrdinalIgnoreCase)) return false;
            matches++;
            return true;
        });
        var rows=Order(filtered,item,Sort).Take(limit).ToArray();
        token.ThrowIfCancellationRequested();
        return (rows,matches);
    }

    // All rows have the same parent. Unknown sizes sort after real zeros, but names are always known.
    internal static IOrderedEnumerable<T> Order<T>(IEnumerable<T> rows,Func<T,Usage> item,int sort=0)
    {
        string PathOf(T row)=>item(row).Path;
        if(sort==2) return rows.OrderBy(PathOf,StringComparer.OrdinalIgnoreCase).ThenBy(PathOf,StringComparer.Ordinal);
        var known=rows.OrderByDescending(row=>item(row).Available);
        var size=sort==1 ? known.ThenBy(row=>item(row).Size) : known.ThenByDescending(row=>item(row).Size);
        return size.ThenBy(PathOf,StringComparer.OrdinalIgnoreCase).ThenBy(PathOf,StringComparer.Ordinal);
    }
}

internal sealed class DirectoryPreview
{
    internal sealed record Frame(long Version,Usage[] Rows,int Matches,int Files,long Bytes,int Skipped,int Errors);
    private sealed class Folder(string path)
    {
        internal readonly string Path=path;
        internal long Bytes;
        internal string Status="complete";
    }

    // Only direct entries are retained. Descendant files increment one root-level folder.
    private readonly object gate=new();
    private readonly List<Usage> direct=[];
    private readonly List<Folder> folders=[];
    private long version,bytes;
    private int files,skipped,errors;

    internal int AddFolder(string path)
    {
        lock(gate)
        {
            folders.Add(new(path));
            version++;
            return folders.Count-1;
        }
    }

    internal void AddFile(int index,string path,long size)
    {
        lock(gate)
        {
            if(index<0) direct.Add(new(path,size,false,"complete",0));
            else folders[index].Bytes=checked(folders[index].Bytes+size);
            bytes=checked(bytes+size);
            files++;
            version++;
        }
    }

    internal void Coverage(int index,bool top,string status,int omitted,int failed)
    {
        lock(gate)
        {
            if(index>=0) folders[index].Status=top ? status : "partial";
            skipped=omitted;
            errors=failed;
            version++;
        }
    }

    internal Frame? Snapshot(DirectoryQuery query,long previous,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Usage[] entries;
        Frame frame;
        lock(gate)
        {
            if(version==previous) return null;
            entries=new Usage[direct.Count+folders.Count];
            direct.CopyTo(entries);
            int i=direct.Count;
            foreach(var folder in folders)
                entries[i++]=new(folder.Path,folder.Bytes,true,folder.Status,0);
            frame=new(version,[],0,files,bytes,skipped,errors);
        }
        var (rows,matches)=query.Select(entries,x=>x,token,100);
        return frame with { Rows=rows,Matches=matches };
    }
}
