using System.Diagnostics;
using System.IO;

namespace LocalSweep;

internal sealed partial record IndexedFile(string Path,long Size,DateTime Modified)
{
    internal FileIdentity Identity { get; init; }
    internal DateTime Created { get; init; }
    internal FileAttributes Attributes { get; init; }
}

internal sealed class FileInventory
{
    internal const FileAttributes Skip=Scanner.Skip;

    private sealed class Folder(string path)
    {
        internal string Path { get; }=path;
        internal string Status { get; set; }="complete";
        internal long Bytes { get; set; }
        internal List<Folder> Children { get; }=[];
        internal List<IndexedFile> Files { get; }=[];
    }

    private readonly Dictionary<string,Folder> folders=new(StringComparer.Ordinal);
    private readonly SizeIndex sizes;
    internal string Root { get; }
    internal IndexedFile[] Files { get; }
    internal long Bytes => folders[Root].Bytes;
    internal int Errors { get; private set; }
    internal int Skipped { get; private set; }

    internal static Task<FileInventory> ScanAsync(string root,IProgress<string>? progress,CancellationToken token) =>
        ScanAsync(root,progress,token,folder=>folder.EnumerateFileSystemInfos());

    internal static Task<FileInventory> ScanAsync(string root,IProgress<string>? progress,CancellationToken token,
        Func<DirectoryInfo,IEnumerable<FileSystemInfo>> readDirectory) =>
        Task.Run(()=>new FileInventory(Scanner.LocalDirectory(root),progress,token,readDirectory),token);

    internal static bool AllowedFolder(string path)
    {
        if (ProtectedPaths.NoRead(path)) return false;
        var chain=new Stack<DirectoryInfo>();
        for (DirectoryInfo? d=new(path);d!=null;d=d.Parent) chain.Push(d);
        foreach (var folder in chain)
        {
            // Windows may mark the drive root itself as System.
            var mask=folder.Parent==null ? Skip & ~FileAttributes.System : Skip;
            if ((File.GetAttributes(folder.FullName) & mask)!=0) return false;
        }
        return !ProtectedPaths.SyncFolder(path);
    }

    internal static bool ReadFailure(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private FileInventory(string root,IProgress<string>? progress,CancellationToken token,
        Func<DirectoryInfo,IEnumerable<FileSystemInfo>> readDirectory)
    {
        Root=root;
        var pending=new List<Folder>{new(root)};
        folders.Add(root,pending[0]);
        var all=new List<IndexedFile>();
        var watch=Stopwatch.StartNew();
        progress?.Report("正在列出本機檔案…");
        for (int index=0;index<pending.Count;index++)
        {
            token.ThrowIfCancellationRequested();
            var folder=pending[index];
            try
            {
                if (!AllowedFolder(folder.Path))
                {
                    Skipped++;
                    folder.Status="unavailable";
                    continue;
                }
                foreach (var entry in readDirectory(new DirectoryInfo(folder.Path)))
                {
                    token.ThrowIfCancellationRequested();
                    if (progress!=null && watch.ElapsedMilliseconds>=200)
                    {
                        progress.Report($"已列出 {all.Count:N0} 個檔案，略過 {Skipped:N0}，讀取失敗 {Errors:N0}");
                        watch.Restart();
                    }
                    try
                    {
                        if ((entry.Attributes & Skip)!=0 || ProtectedPaths.NoRead(entry.FullName))
                        {
                            Skipped++;
                            folder.Status="partial";
                        }
                        else if (entry is DirectoryInfo)
                        {
                            var child=new Folder(entry.FullName);
                            folders.Add(child.Path,child);
                            folder.Children.Add(child);
                            pending.Add(child);
                        }
                        else if (FileIdentity.Inspect(entry.FullName) is { } file)
                        {
                            folder.Files.Add(file);
                            all.Add(file);
                            folder.Bytes=checked(folder.Bytes+file.Size);
                        }
                        else
                        {
                            Skipped++;
                            folder.Status="partial";
                        }
                    }
                    catch (Exception e) when (ReadFailure(e))
                    {
                        Errors++;
                        folder.Status="partial";
                    }
                }
            }
            catch (Exception e) when (ReadFailure(e))
            {
                Errors++;
                folder.Status=folder.Files.Count==0 && folder.Children.Count==0 ? "unavailable" : "partial";
            }
        }

        // Parents precede their children in the queue. Fold each subtree into its parent once.
        for (int index=pending.Count-1;index>=0;index--)
        {
            token.ThrowIfCancellationRequested();
            var folder=pending[index];
            foreach (var child in folder.Children)
            {
                folder.Bytes=checked(folder.Bytes+child.Bytes);
                if (child.Status!="complete") folder.Status="partial";
            }
        }
        Files=all.ToArray();
        sizes=new SizeIndex(Files);
        token.ThrowIfCancellationRequested();
    }

    internal Usage[] Children(string path)
    {
        if (!folders.TryGetValue(Path.TrimEndingDirectorySeparator(path),out var folder)) return [];
        return folder.Children.Select(c=>new Usage(c.Path,c.Bytes,true,c.Status,folder.Bytes))
            .Concat(folder.Files.Select(f=>new Usage(f.Path,f.Size,false,"complete",folder.Bytes)))
            .OrderByDescending(row=>row.Size).ThenBy(row=>row.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal IndexedFile[] Large(long minBytes,string query,CancellationToken token=default) =>
        sizes.Large(minBytes,query,token);
}

// Sort references once on the scan worker. Preserve enumeration order for duplicate comparisons.
internal sealed class SizeIndex(IndexedFile[] files)
{
    private readonly IndexedFile[] ordered=files.OrderByDescending(f=>f.Size)
        .ThenBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();

    internal IndexedFile[] Large(long minBytes,string query,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        // First file below the inclusive minimum. Search only the eligible prefix.
        int start=0,end=ordered.Length;
        while (start<end)
        {
            int middle=start+(end-start)/2;
            if (ordered[middle].Size>=minBytes) start=middle+1;
            else end=middle;
        }
        if (start==0) return [];
        return query.Length==0 ? ordered[..start] : Search(start,query,token);
    }

    private IndexedFile[] Search(int count,string query,CancellationToken token)
    {
        return ordered.Take(count).Where(file=>
        {
            token.ThrowIfCancellationRequested();
            return file.Path.Contains(query,StringComparison.OrdinalIgnoreCase);
        }).ToArray();
    }
}
