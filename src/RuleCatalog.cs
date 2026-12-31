using System.IO;

namespace LocalSweep;

// The production adapter always supplies Windows' known folders. Tests use private roots.
internal sealed record RuleRoots(string Local,string Roaming,string Profile,string Windows,string ProgramData)
{
    internal string? UserTemp {get;init;}
    internal Func<string,string?> GoEnvironment {get;init;}=_=>null;
    internal Func<string?> DownloadsPath { get; init; } = ()=>Path.Combine(Profile,"Downloads");
    public static RuleRoots Current => new(
        Folder(Environment.SpecialFolder.LocalApplicationData),Folder(Environment.SpecialFolder.ApplicationData),
        Folder(Environment.SpecialFolder.UserProfile),Folder(Environment.SpecialFolder.Windows),
        Folder(Environment.SpecialFolder.CommonApplicationData)) {
            DownloadsPath=DeepRules.Downloads,UserTemp=Environment.GetEnvironmentVariable("TEMP"),
            GoEnvironment=Environment.GetEnvironmentVariable
        };

    private static string Folder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
}

internal static class RuleCatalog
{
    internal const string BunCache = @".bun\install\cache";

    internal static Rule[] ForScope(string scope,RuleRoots roots,CancellationToken token,out int errors)
    {
        token.ThrowIfCancellationRequested();
        var result=new List<Rule>();
        int unreadable=0;
        bool Relevant(string root) => Path.IsPathFullyQualified(root) &&
            (Scanner.Within(scope,root) || Scanner.Within(root,scope));
        void Add(Rule rule)
        {
            if (Relevant(rule.Root)) result.Add(rule);
        }

        // Never look for generic "Cache" names across a drive. Resolve just the
        // first child of each known profile store, even for a scan inside a cache.
        void Profiles(string root,Action<string> visit,bool firefox=false)
        {
            if (!Relevant(root)) return;
            try
            {
                if (!Scanner.AllowedAncestors(root,new(root,"",""))) return;
                IEnumerable<DirectoryInfo> profiles;
                if (scope.Length>root.Length && Scanner.Within(scope,root))
                {
                    var name=scope[(root.Length+1)..].Split(Path.DirectorySeparatorChar,2)[0];
                    if (name.Length==0 || name.EndsWith('.') || name.EndsWith(' ')) return;
                    profiles=[new DirectoryInfo(Path.Combine(root,name))];
                }
                else profiles=new DirectoryInfo(root).EnumerateDirectories();

                foreach (var profile in profiles)
                {
                    token.ThrowIfCancellationRequested();
                    if (!firefox && !ChromiumProfile(profile.Name)) continue;
                    try
                    {
                        var attributes=File.GetAttributes(profile.FullName);
                        if ((attributes & (Scanner.Skip | FileAttributes.Directory))==FileAttributes.Directory)
                            visit(profile.FullName);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable++; }
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable++; }
        }

        foreach (var rule in Scanner.Legacy(roots.Local)) Add(rule);

        void Cache(string root,string leaf,string id,string group,string label,string owners,string? marker)
        {
            Add(new(Path.Combine(root,leaf),label,"指定的應用程式快取，下次使用可能需重新下載或編譯。")
            {
                Id=id,Group=group,Impact=Impact.Rebuildable,Owners=owners,LockPath=marker
            });
        }
        void Browser(string root,string id,string label,string owner,bool useLegacyDefault=false,bool opera=false)
        {
            string marker=Path.Combine(root,"lockfile");
            void Profile(string dir)
            {
                void Leaf(string leaf,string kind,string suffix) =>
                    Cache(dir,leaf,id+"."+kind,"瀏覽器",label+suffix,owner,marker);
                if (!useLegacyDefault || !Path.GetFileName(dir).Equals("Default",StringComparison.OrdinalIgnoreCase))
                {
                    Leaf(@"Cache\Cache_Data","data"," 快取");
                    Leaf(@"Code Cache\js","js"," 程式碼快取");
                }
                Leaf("GPUCache","gpu"," GPU 快取");
            }
            if (opera) Profile(root);
            Profiles(root,Profile);
            Cache(root,"ShaderCache",id+".shader","瀏覽器",label+" 著色器快取",owner,marker);
        }
        Browser(Path.Combine(roots.Local,@"Google\Chrome\User Data"),"chrome","Chrome","chrome",true);
        Browser(Path.Combine(roots.Local,@"Microsoft\Edge\User Data"),"edge","Edge","msedge",true);
        Browser(Path.Combine(roots.Local,@"BraveSoftware\Brave-Browser\User Data"),"brave","Brave","brave");
        foreach (var folder in new[]{roots.Local,roots.Roaming})
            Browser(Path.Combine(folder,@"Opera Software\Opera Stable"),"opera","Opera","opera",opera:true);
        const string firefox=@"Mozilla\Firefox\Profiles";
        Profiles(Path.Combine(roots.Local,firefox),dir=>
        {
            string marker=Path.Combine(roots.Roaming,firefox,Path.GetFileName(dir),"parent.lock");
            if (!Path.IsPathFullyQualified(marker)) { unreadable++; return; }
            Cache(dir,"cache2","firefox.data","瀏覽器","Firefox 快取","firefox",marker);
            Cache(dir,"startupCache","firefox.startup","瀏覽器","Firefox 啟動快取","firefox",marker);
        },firefox:true);

        void App(string root,string id,string label,string owners,string? marker=null)
        {
            void Leaf(string leaf,string kind,string suffix) =>
                Cache(root,leaf,id+"."+kind,"應用程式",label+suffix,owners,marker);
            Leaf("Cache","data"," 快取");
            Leaf("Code Cache","code"," 程式碼快取");
            Leaf("GPUCache","gpu"," GPU 快取");
            if (id=="vscode") Leaf("CachedData","compiled"," 編譯快取");
        }
        App(Path.Combine(roots.Roaming,"discord"),"discord","Discord","Discord");
        App(Path.Combine(roots.Roaming,"Slack"),"slack","Slack","slack");
        App(Path.Combine(roots.Roaming,"Code"),"vscode","VS Code","Code");
        App(Path.Combine(roots.Roaming,@"Microsoft\Teams"),"teams.classic","Teams 經典版","Teams");
        string teams=Path.Combine(roots.Local,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView");
        Profiles(teams,dir=>App(dir,"teams.webview","Teams","ms-teams",Path.Combine(teams,"lockfile")));

        void Shader(string folder,string relative,string id,string vendor)
        {
            Add(new(Path.Combine(folder,relative),vendor+" 著色器快取","重新編譯著色器可能令遊戲或應用程式短暫卡頓。")
            {
                Id="gpu."+id,Group="顯示卡",Impact=Impact.Rebuildable,Access=RuleAccess.Confirm
            });
        }
        Shader(roots.Local,@"NVIDIA\DXCache","nvidia.dx","NVIDIA");
        Shader(roots.Local,@"NVIDIA\GLCache","nvidia.gl","NVIDIA");
        Shader(roots.Local,@"NVIDIA Corporation\NV_Cache","nvidia.nv","NVIDIA");
        Shader(roots.Local,@"Temp\NVIDIA Corporation\NV_Cache","nvidia.temp","NVIDIA");
        Shader(roots.Local,@"AMD\DXCache","amd.dx","AMD");
        Shader(roots.Local,@"AMD\GLCache","amd.gl","AMD");
        Shader(roots.Local,@"AMD\VkCache","amd.vk","AMD");
        Shader(roots.Local,@"Intel\ShaderCache","intel.local","Intel");
        Shader(roots.Roaming,@"Intel\ShaderCache","intel.roaming","Intel");

        void Store(string folder,string relative,string id,string label)
        {
            Add(new(Path.Combine(folder,relative),label,"由套件工具管理，可能共用或供離線使用。請使用原工具管理。")
            {
                Id=id,Group="開發工具",Impact=Impact.Blocked,Access=RuleAccess.AnalyzeOnly
            });
        }
        Store(roots.Local,@"npm-cache\_cacache","npm.content","npm 內容快取");
        Store(roots.Local,@"pnpm\store","pnpm.store","pnpm 共用儲存區");
        Store(roots.Local,@"Yarn\Cache","yarn.cache","Yarn 快取");
        Store(roots.Local,@"pip\Cache\http","pip.http.legacy","pip 舊版 HTTP 快取");
        Store(roots.Local,@"NuGet\plugins-cache","nuget.plugins","NuGet 外掛快取");
        Store(roots.Profile,@".cargo\registry\cache","cargo.cache","Cargo 套件快取");
        Store(roots.Profile,BunCache,"bun.cache","Bun 套件快取");

        void Windows(string folder,string relative,string id,string label,string reason,
            string[]? extensions=null,string? prefix=null,int days=7,bool topOnly=false)
        {
            Add(new(Path.Combine(folder,relative),label,reason,extensions)
            {
                Id="windows."+id,Group="Windows",Impact=Impact.Blocked,Access=RuleAccess.AnalyzeOnly,
                Prefix=prefix,MinDays=days,TopOnly=topOnly
            });
        }
        Windows(roots.Windows,"Temp","temp","系統暫存","系統服務可能仍在使用。",[".tmp",".temp",".log"]);
        Windows(roots.Local,"Temp","msi.user","安裝記錄","Windows Installer 診斷記錄。",[".log"],"MSI",30);
        Windows(roots.Windows,"Temp","msi.system","安裝記錄","Windows Installer 診斷記錄。",[".log"],"MSI",30);
        const string wer=@"Microsoft\Windows\WER";
        Windows(roots.ProgramData,wer+@"\ReportQueue","wer.queue","等待傳送的錯誤報告","可能仍在等待 Windows 處理。");
        Windows(roots.ProgramData,wer+@"\ReportArchive","wer.archive","已封存的錯誤報告","可能仍有診斷用途。");
        Windows(roots.Local,@"Microsoft\Windows\Explorer","thumbs","縮圖快取","由檔案總管維護，重建需時。",
            [".db"],"thumbcache_",topOnly:true);
        Windows(roots.Windows,@"SoftwareDistribution\Download","update","Windows Update 下載","更新可能尚未安裝完成。");

        token.ThrowIfCancellationRequested();
        errors=unreadable;
        return result.ToArray();
    }

    internal static bool ChromiumProfile(string name)
    {
        const string prefix="Profile ";
        return name.Equals("Default",StringComparison.OrdinalIgnoreCase) ||
            (name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && name.Length>prefix.Length &&
             name.AsSpan(prefix.Length).IndexOfAnyExceptInRange('0','9')<0);
    }
}
