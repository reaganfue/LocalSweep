using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal static partial class ExtendedRules
{
    private const string Claude="Claude Code",Codex="Codex",Cursor="Cursor Agent",Copilot="GitHub Copilot CLI";
    private const string AiKeep="無法確認安裝版本、更新或使用狀態，已全部保留。請等更新完成、關閉工具後重掃。";
    private const string AiView="僅供查看，請透過原工具管理版本。";

    // One failed installation must not suppress the others. Nothing here enters
    // the recycling path, even after a successful second observation.
    internal static IEnumerable<ExtendedTarget> AiReleases(RuleRoots roots,ExtendedOptions options,
        CancellationToken token,Func<string,string[],bool?>? idle=null,Func<string,string?>? link=null,
        Func<string,bool>? unlocked=null,Func<string,bool>? syncFolder=null)
    {
        if(!options.AI) yield break;
        foreach(var (tool,home) in new[]
        {
            (Claude,Path.Combine(roots.Profile,@".local\share\claude\versions")),
            (Codex,Path.Combine(roots.Profile,@".codex\packages\standalone")),
            (Cursor,Path.Combine(roots.Local,"cursor-agent")),
            (Copilot,Path.Combine(roots.Local,@"copilot\pkg\win32-x64")),
            (Copilot,Path.Combine(roots.Local,@"copilot\pkg\win32-arm64"))
        })
        {
            token.ThrowIfCancellationRequested();
            ExtendedTarget[] rows;
            try
            {
                AiInventory Read()=>new(roots,options,token,tool,home,link,unlocked ?? FileIdentity.Available,
                    syncFolder ?? ProtectedPaths.SyncFolder);
                var first=Read();
                if(!first.Found) continue;
                rows=first.Old();
                if(rows.Length==0) continue;
                var files=first.Code.ToArray();
                if((idle ?? AiIdle)(tool,files)!=true || !first.Matches(Read())) throw new IOException();
            }
            catch(Exception e) when(ReadFailure(e) || e is InvalidOperationException or DllNotFoundException
                or EntryPointNotFoundException)
            {
                rows=[new(home,tool,"安裝版本保留",true,()=>false,AiKeep){Cost="僅查看"}];
            }
            token.ThrowIfCancellationRequested();
            foreach(var row in rows) yield return row;
        }
    }

    private sealed class AiInventory
    {
        private const string Semver=@"[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}";
        private const string CodexName=Semver+@"(?:[-.][0-9A-Za-z.]{1,64})?-(?:x86_64|aarch64)-pc-windows-msvc";
        private const string CursorName=@"[0-9]{4}\.[0-9]{2}\.[0-9]{2}(?:-[0-9]{2}-[0-9]{2}-[0-9]{2})?-[a-f0-9]+";
        private readonly Dictionary<string,IndexedFile> stamps=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,Version> versions=new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> pins=new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> renamed=[];
        private readonly CancellationToken token;
        private readonly string tool,home;
        private readonly Func<string,bool> unlocked,syncFolder;
        private readonly ExtendedOptions options;
        private string? current,visible,marker;
        private int visited;
        internal bool Found {get;}
        internal List<string> Code {get;}=[];

        internal AiInventory(RuleRoots roots,ExtendedOptions options,CancellationToken token,string tool,string home,
            Func<string,string?>? link,Func<string,bool> unlocked,Func<string,bool> syncFolder)
        {
            this.options=options;
            this.token=token;
            this.tool=tool;
            this.home=home;
            this.unlocked=unlocked;
            this.syncFolder=syncFolder;
            // Check all independent evidence paths before probing even one.
            string bin=Path.Combine(roots.Profile,@".local\bin");
            string locks=Path.Combine(roots.Profile,@".local\state\claude\locks");
            string launcher=Path.Combine(roots.Local,@"Programs\OpenAI\Codex\bin");
            if(options.Overlaps(home) || tool==Claude && (options.Overlaps(bin) || options.Overlaps(locks)) ||
                tool==Codex && options.Overlaps(launcher)) return;
            if(tool==Codex ? ProtectedPaths.IsSensitiveTree(roots.Profile) || ProtectedPaths.InventoryOnly(home) :
                ProtectedPaths.IsSensitiveTree(home)) return;
            if(!Chain(home)) return;
            Found=true;
            switch(tool)
            {
                case Claude: ReadClaude(bin,locks); break;
                case Codex: ReadCodex(launcher,link); break;
                case Cursor: ReadCursor(); break;
                case Copilot: ReadCopilot(); break;
            }
        }

        internal bool Matches(AiInventory other)=>other.Found && current==other.current && visible==other.visible &&
            marker==other.marker && stamps.Count==other.stamps.Count &&
            stamps.All(p=>other.stamps.TryGetValue(p.Key,out var stamp) && stamp==p.Value);

        internal ExtendedTarget[] Old()
        {
            if(versions.Count==0) throw new IOException();
            var newest=versions.Values.Max();
            return versions.Where(v=>v.Value<newest && !pins.Contains(v.Key)).Select(v=>v.Key).Concat(renamed)
                .Select(path=>new ExtendedTarget(path,tool,$"舊版 {Path.GetFileName(path)}",tool!=Claude,
                    ()=>false,AiView){Cost="僅查看"}).ToArray();
        }

        private static bool Pattern(string name,string pattern)=>Regex.IsMatch(name,@"\A"+pattern+@"\z",
            RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);

        // Only explicit missing-path errors mean absent. In particular, an
        // unreadable update lock or link must not look like an idle install.
        private static FileAttributes? Attributes(string path)
        {
            try {return File.GetAttributes(path);}
            catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return null;}
        }

        private bool Chain(string path)
        {
            if(path.Length<=3 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
                path.AsSpan(3).Contains(':') || Path.GetFullPath(path)!=path ||
                path.Split('\\').Any(s=>s.EndsWith(' ') || s.EndsWith('.')) || ProtectedPaths.NoRead(path) ||
                new DriveInfo(path[..3]).DriveType!=DriveType.Fixed) throw new IOException();
            string parent=path[..3];
            if((File.GetAttributes(parent)&(Scanner.Skip&~FileAttributes.System))!=0 || syncFolder(parent))
                throw new IOException();
            foreach(var part in path[3..].Split('\\'))
            {
                token.ThrowIfCancellationRequested();
                parent=Path.Combine(parent,part);
                if(Attributes(parent)==null) return false;
                DirectoryStamp(parent);
            }
            return true;
        }

        private void DirectoryStamp(string path)
        {
            if(ProtectedPaths.NoRead(path) || ProtectedPaths.InventoryOnly(path) ||
                FileIdentity.InspectDirectory(path) is not {} stamp || syncFolder(path)) throw new IOException();
            // Ancestor directories shared with other applications may receive
            // unrelated writes. Their identities must still match.
            if(!Scanner.Within(path,home)) stamp=stamp with {Modified=default};
            if(stamps.TryGetValue(path,out var before) && stamp!=before) throw new IOException();
            stamps[path]=stamp;
        }

        private IndexedFile FileStamp(string path,bool code=false,bool empty=false)
        {
            token.ThrowIfCancellationRequested();
            if(options.Overlaps(path) || ProtectedPaths.InventoryOnly(path) ||
                FileIdentity.Inspect(path) is not {} stamp || !empty && stamp.Size==0 ||
                !unlocked(path) || !stamps.TryAdd(path,stamp)) throw new IOException();
            if(code)
            {
                if(Code.Count>=1024) throw new IOException();
                Code.Add(path);
            }
            return stamp;
        }

        // Do not use best-effort enumeration to infer that an update is absent.
        private IEnumerable<FileSystemInfo> Entries(string path,string glob="*")
        {
            DirectoryStamp(path);
            foreach(var item in new DirectoryInfo(path).EnumerateFileSystemInfos(glob))
            {
                token.ThrowIfCancellationRequested();
                if(++visited>50000 || (item.Attributes&Scanner.Skip)!=0 || options.Overlaps(item.FullName) ||
                    item.Name.EndsWith('.') || item.Name.EndsWith(' ')) throw new IOException();
                yield return item;
            }
        }

        private void ReadClaude(string bin,string locks)
        {
            if(Chain(locks) && Entries(locks).Any() || !Chain(bin)) throw new IOException();
            var launcher=FileStamp(Path.Combine(bin,"claude.exe"),code:true);
            foreach(var entry in Entries(home))
            {
                if(entry is not FileInfo || !Pattern(entry.Name,Semver)) throw new IOException();
                var file=FileStamp(entry.FullName,code:true);
                versions.Add(file.Path,Version.Parse(entry.Name));
                if(file.Size==launcher.Size) pins.Add(file.Path);
            }
            if(pins.Count==0) throw new IOException();
            foreach(var entry in Entries(bin,"claude.exe.*"))
            {
                // The Win32 wildcard also matches the unsuffixed launcher.
                if(entry.FullName.Equals(launcher.Path,Ignore)) continue;
                if(entry is not FileInfo || !Pattern(entry.Name,@"claude\.exe\.old\.[0-9]{1,20}(?:\.[0-9]{1,10})?"))
                    throw new IOException();
                renamed.Add(FileStamp(entry.FullName,code:true).Path);
            }
        }

        private void ReadCursor()
        {
            string root=Path.Combine(home,"versions");
            foreach(var ext in new[]{".cmd",".ps1",".exe"})
            {
                string script=Path.Combine(home,"cursor-agent"+ext);
                if(Attributes(script)!=null) FileStamp(script,code:true);
            }
            if(Code.Count==0) throw new IOException();
            bool? longForm=null;
            foreach(var dir in Entries(root))
            {
                // A normal installation leaves the promotion script in place.
                // Inspect it with the launchers, never invoke it or read its text.
                if(dir is FileInfo && dir.Name.Equals("promote-staged.cmd",Ignore))
                {
                    FileStamp(dir.FullName,code:true);
                    continue;
                }
                if(dir is DirectoryInfo && dir.Name.Equals("pending-launchers",Ignore))
                {
                    if(Entries(dir.FullName).Any()) throw new IOException();
                    continue;
                }
                if(dir is not DirectoryInfo || !Pattern(dir.Name,CursorName)) throw new IOException();
                bool full=dir.Name.Split('-').Length==5;
                if(longForm!=null && longForm!=full ||
                    !DateTime.TryParseExact(dir.Name[..(full ? 19 : 10)],full ? "yyyy.MM.dd-HH-mm-ss" : "yyyy.MM.dd",
                        CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)) throw new IOException();
                longForm=full;
                ReadPackage(dir.FullName);
                // An interrupted update can leave native dependencies or an
                // alias but no entry point. Only count a known package layout.
                bool HasFile(string name)=>stamps.TryGetValue(Path.Combine(dir.FullName,name),out var file) &&
                    file.Size>0 && !file.Attributes.HasFlag(FileAttributes.Directory);
                if(!HasFile("cursor-agent.exe") && !(HasFile("node.exe") && HasFile("index.js")))
                    throw new IOException();
                versions.Add(dir.FullName,new(date.Year,date.Month,date.Day));
            }
        }

        private void ReadCopilot()
        {
            foreach(var entry in Entries(home))
            {
                if(entry is not DirectoryInfo || !Pattern(entry.Name,Semver)) throw new IOException();
                versions.Add(entry.FullName,Version.Parse(entry.Name));
                ReadPackage(entry.FullName);
                if(!stamps.TryGetValue(Path.Combine(entry.FullName,".extraction-complete"),out var marker) ||
                    marker.Attributes.HasFlag(FileAttributes.Directory)) throw new IOException();
            }
        }

        // Cursor and Copilot can load native code from nested folders. Inspect
        // metadata only, rejecting a partially unpacked or uninspectable tree.
        private void ReadPackage(string root)
        {
            int start=Code.Count;
            string? running=tool==Cursor ? Path.Combine(root,".running") : null;
            var pending=new Stack<string>();
            pending.Push(root);
            while(pending.TryPop(out var path))
            foreach(var item in Entries(path))
            {
                // Empty marker directories can outlive a session.
                if(running!=null && (path.Equals(running,Ignore) ||
                    item.FullName.Equals(running,Ignore) && item is not DirectoryInfo)) throw new IOException();
                if(Personal(item) || ProtectedPaths.Contains(item.FullName,new(root,"","")) ||
                    item.Name.EndsWith(".new",Ignore) || item.Name.EndsWith(".lock",Ignore)) throw new IOException();
                if(item is DirectoryInfo) pending.Push(item.FullName);
                else
                {
                    bool code=item.Extension.ToLowerInvariant() is ".exe" or ".dll" or ".node";
                    FileStamp(item.FullName,code,empty:!code);
                }
            }
            if(Code.Count==start) throw new IOException();
        }

        // .codex remains a protected tree. Do not enumerate it, the standalone
        // installation or any version's contents. Read only the version marker.
        private void ReadCodex(string launcher,Func<string,string?>? link)
        {
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CODEX_INSTALL_DIR")) ||
                Attributes(Path.Combine(home,"install.lock.d"))!=null) throw new IOException();
            string installLock=Path.Combine(home,"install.lock");
            if(Attributes(installLock)!=null) FileStamp(installLock,empty:true);
            string releases=Path.Combine(home,"releases");
            foreach(var release in Entries(releases))
            {
                if(release is not DirectoryInfo || !Pattern(release.Name,CodexName)) throw new IOException();
                string bin=Path.Combine(release.FullName,"bin");
                DirectoryStamp(release.FullName);
                DirectoryStamp(bin);
                FileStamp(Path.Combine(bin,"codex.exe"),code:true);
                // Never order two different builds of the same numeric version.
                var core=release.Name.Split('-')[0].Split('.');
                versions.Add(release.FullName,new(int.Parse(core[0]),int.Parse(core[1]),int.Parse(core[2])));
            }
            link??=LinkText;
            current=link(Path.Combine(home,"current"));
            if(current==null || !versions.ContainsKey(current)) throw new IOException();
            pins.Add(current);
            if(Chain(Path.GetDirectoryName(launcher)!))
            {
                visible=link(launcher);
                if(visible!=null && !visible.Equals(Path.Combine(current,"bin"),Ignore)) throw new IOException();
            }
            string update=Path.Combine(home,"auto-update-version");
            if(Attributes(update)==null) return;
            var stamp=FileStamp(update);
            if(stamp.Size>256) throw new IOException();
            using var stream=FileIdentity.OpenIndexed(stamp);
            var bytes=new byte[stamp.Size];
            stream.ReadExactly(bytes);
            FileIdentity.VerifyIndexed(stream,stamp);
            marker=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF').Trim();
            if(!Pattern(marker,CodexName) || !versions.ContainsKey(Path.Combine(releases,marker))) throw new IOException();
            pins.Add(Path.Combine(releases,marker));
        }

        private static string? LinkText(string path)
        {
            if(Attributes(path) is not {} attributes) return null;
            if((attributes&(Scanner.Skip|FileAttributes.Directory))!=(FileAttributes.Directory|FileAttributes.ReparsePoint))
                throw new IOException();
            // Compare the text with the independently inspected direct child.
            // Never resolve, open, or normalize a supplied target.
            return new DirectoryInfo(path).LinkTarget ?? throw new IOException();
        }
    }

    // Exclusive file opens alone cannot detect a mapped or renamed executable.
    // Query only this installation's files. No stop or restart operation.
    private static bool? AiIdle(string tool,string[] files)
    {
        if(files.Length==0 || RmStartSession(out uint session,0,new StringBuilder(64))!=0) return null;
        bool idle;
        uint end;
        try
        {
            uint count=0;
            idle=RmRegisterResources(session,(uint)files.Length,files,0,IntPtr.Zero,0,IntPtr.Zero)==0 &&
                RmGetList(session,out uint needed,ref count,IntPtr.Zero,out uint reasons)==0 &&
                needed==0 && count==0 && reasons==0;
        }
        finally {end=RmEndSession(session);}
        return idle && end==0;
    }

    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint RmStartSession(out uint session,uint flags,StringBuilder key);
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint RmRegisterResources(uint session,uint count,string[] files,uint appCount,
        IntPtr apps,uint serviceCount,IntPtr services);
    [DllImport("rstrtmgr.dll",ExactSpelling=true)]
    private static extern uint RmGetList(uint session,out uint needed,ref uint count,IntPtr apps,out uint reasons);
    [DllImport("rstrtmgr.dll",ExactSpelling=true)]
    private static extern uint RmEndSession(uint session);
}
