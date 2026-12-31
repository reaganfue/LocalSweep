using System.IO;
using System.Security.Cryptography;

namespace LocalSweep;

internal static partial class ExtendedRules
{
    private static string PackageNote(string tool)=>tool switch
    {
        "Go 模組"=>"模組下載可能供其他專案離線使用，不含已解壓的原始碼。請用 Go 管理。",
        "Node npm" or "Node pnpm"=>"可能跨專案共用。若要永久清除，請至「系統維護 → 進階快取」另行核對。",
        "NuGet 外掛" or "Terraform"=>"外掛可能跨專案使用，請透過原工具管理。",
        _=>tool+" 可能跨專案共用。請用原工具核對快取及離線需求。"
    };

    // Go names standalone build outputs after their SHA-256. Never offer an
    // index, a whole bucket, an unpacked executable directory or a module.
    private static IEnumerable<ExtendedTarget> GoCache(RuleRoots roots,ExtendedOptions options,CancellationToken token)
    {
        var root=Path.Combine(roots.Local,"go-build");
        if(options.Overlaps(root) || !Folder(root)) yield break;
        const string label="Go 建置快取";
        const string review="這是可重新編譯的 Go 建置檔。回收後下次建置可能較慢。";
        const string keep="無法核實標準格式或目前有工具使用，保留快取。請關閉開發工具後重掃。";
        var owner=new Rule(root,label,review){Owners="go|gofmt|gopls|compile|link|cgo|goenv"};
        string readme=Path.Combine(root,"README");
        FileIdentity? rootId=FileIdentity.Read(root,directory:true);
        bool Recognized(CancellationToken stop)
        {
            if(options.Overlaps(root) || rootId==null || !Folder(root) || FileIdentity.Read(root,directory:true)!=rootId ||
                new[]{"GOCACHE","GOCACHEPROG","GOENV"}.Any(key=>!string.IsNullOrEmpty(roots.GoEnvironment(key))))
                return false;
            // A stored Go environment may override the default location. Do
            // not read the user's configuration or run a program to find out.
            var config=Path.Combine(roots.Roaming,"go");
            if(options.Overlaps(Path.Combine(config,"env")) || ProtectedPaths.IsSensitiveTree(config)) return false;
            try
            {
                if(!FileInventory.AllowedFolder(config)) return false;
                if(Directory.EnumerateFileSystemEntries(config,"env").Any()) return false;
            }
            catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException) { }
            foreach(var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                stop.ThrowIfCancellationRequested();
                if((item.Attributes&FileInventory.Skip)!=0) return false;
                if(item is DirectoryInfo)
                {
                    if(item.Name.Length!=2 || !Hex(item.Name)) return false;
                }
                else if(item.Name is not ("README" or "trim.txt") || FileIdentity.Read(item.FullName)==null) return false;
            }
            if(new UsageGuard().Check(owner,readme)!=null || FileIdentity.Inspect(readme) is not {Size:>0 and <=4096} marker)
                return false;
            using var input=FileIdentity.OpenIndexed(marker);
            var bytes=new byte[marker.Size];
            input.ReadExactly(bytes);
            FileIdentity.VerifyIndexed(input,marker);
            return bytes.AsSpan().StartsWith("This directory holds cached build artifacts from the Go build system."u8);
        }
        static bool Hex(string value)=>value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        static FileInfo[] Bucket(DirectoryInfo bucket,CancellationToken stop)
        {
            var files=new List<FileInfo>();
            if(!Folder(bucket.FullName)) return [];
            foreach(var entry in bucket.EnumerateFileSystemInfos())
            {
                stop.ThrowIfCancellationRequested();
                string name=entry.Name;
                if(entry is not FileInfo file || (entry.Attributes&FileInventory.Skip)!=0 ||
                    name.Length!=66 || !name.StartsWith(bucket.Name,StringComparison.Ordinal) ||
                    !Hex(name[..64]) || name[64]!='-' || name[65] is not ('a' or 'd') ||
                    ProtectedPaths.IsSensitiveTree(entry.FullName)) return [];
                if(name[65]=='d') files.Add(file);
            }
            return files.ToArray();
        }
        bool Digest(IndexedFile stamp,CancellationToken stop)
        {
            using var file=FileIdentity.OpenIndexed(stamp);
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[65536];
            while(file.Read(buffer) is int n && n>0)
            {
                stop.ThrowIfCancellationRequested();
                digest.AppendData(buffer,0,n);
            }
            FileIdentity.VerifyIndexed(file,stamp);
            return Convert.ToHexStringLower(digest.GetHashAndReset())==Path.GetFileName(stamp.Path)[..64];
        }

        // Limit the number of content reads. Only the largest 128 old outputs
        // enter verification. Each is bounded so late Shell checks stay finite.
        const long maxBytes=128L<<20;
        FileInfo[] candidates;
        bool valid;
        try
        {
            valid=Recognized(token);
            candidates=valid ? new DirectoryInfo(root).EnumerateDirectories()
                .SelectMany(dir=>Bucket(dir,token))
                .Where(f=>f.Length is >0 and <=maxBytes && Scanner.Old(f.CreationTimeUtc,f.LastWriteTimeUtc,DateTime.UtcNow,30))
                .OrderByDescending(f=>f.Length).ThenBy(f=>f.FullName,StringComparer.Ordinal).Take(128).ToArray() : [];
        }
        catch(Exception e) when(ReadFailure(e)) {valid=false;candidates=[];}
        yield return new(root,label,"僅核對超過 30 天、每檔不超過 128 MiB 的前 128 個最大資料檔。",true,
            ()=>false,valid ? "目錄本身保留。未通過核對及混有其他檔案的分區不回收。" : keep){Cost="僅查看"};

        var scanUsage=new UsageGuard();
        foreach(var item in candidates)
        {
            token.ThrowIfCancellationRequested();
            var bucket=item.Directory!;
            IndexedFile stamp;
            FileIdentity parent;
            try
            {
                if(!Folder(bucket.FullName) || options.Overlaps(root) ||
                    FileIdentity.Read(bucket.FullName,directory:true) is not {} identity ||
                    FileIdentity.Inspect(item.FullName) is not {} file || file.Size!=item.Length ||
                    !Scanner.Old(file.Created,file.Modified,DateTime.UtcNow,30) ||
                    scanUsage.Check(owner,file.Path)!=null || !Digest(file,token)) continue;
                stamp=file;
                parent=identity;
            }
            catch(Exception e) when(ReadFailure(e)) {continue;}
            bool Current()
            {
                try
                {
                    return Recognized(default) && Folder(bucket.FullName) &&
                        FileIdentity.Read(bucket.FullName,directory:true)==parent &&
                        Bucket(bucket,default).Any(f=>f.FullName==stamp.Path) &&
                        FileIdentity.Inspect(stamp.Path)==stamp && Scanner.Old(stamp.Created,stamp.Modified,DateTime.UtcNow,30) &&
                        new UsageGuard().Check(owner,stamp.Path)==null && Digest(stamp,default);
                }
                catch(Exception e) when(ReadFailure(e)){return false;}
            }
            yield return new(stamp.Path,label,review,false,Current){Cost="離線重建"};
        }
    }
}
