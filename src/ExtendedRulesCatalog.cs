using System.IO;

namespace LocalSweep;

// Fixed known-folder paths only. The compatibility view uses the ordinary
// catalog's retention, process and lock rules for all overlapping leaves.
internal static partial class ExtendedRules
{
    private const string CacheReason="下次啟動可能需要重新下載或編譯快取。";
    private const string LogReason="舊記錄或暫存檔，疑難排解時可能仍需要。";
    private const string MediaReason="超過 90 天的錄影、擷取或重播，可能是唯一副本，請先備份。";
    private const string Apps="應用程式", Browser="瀏覽器", Dev="開發工具", Game="遊戲平台";
    private static readonly string[] Chromium=["Cache","Code Cache","GPUCache"];
    private static readonly string[] Dawn=[..Chromium,"DawnGraphiteCache","DawnWebGPUCache"];
    private static readonly string[] Shader=["ShaderCache","GrShaderCache","GraphiteDawnCache"];

    private static Rule[] Catalog(RuleRoots roots,bool system,bool media,CancellationToken token,ExtendedOptions options,
        string? systemPath=null)
    {
        string local=roots.Local, roaming=roots.Roaming, profile=roots.Profile, data=roots.ProgramData;
        string Win(string path)=>Path.Combine(roots.Windows,path);
        string L(string path)=>Path.Combine(local,path);
        string R(string path)=>Path.Combine(roaming,path);
        string P(string path)=>Path.Combine(profile,path);
        string D(string path)=>Path.Combine(data,path);
        var rules=new List<Rule>();
        // A helper only constructs the built-in system rules. Do not discover
        // user profiles or enumerate other applications under elevation.
        if (systemPath!=null)
        {
            AddSystem();
            return rules.Where(r=>Scanner.Within(systemPath,r.Root)).ToArray();
        }
        foreach (var drive in new[]{local,roaming,profile,data,roots.Windows}
            .Where(Path.IsPathFullyQualified).Select(path=>Path.GetPathRoot(path)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var rule in RuleCatalog.ForScope(drive,roots,token,out _))
            {
                if (rule.Id.StartsWith("windows.",Ignore)) continue;
                rules.Add(rule);
            }
        }
        void Add(string root,string group,string label,string owner="",string[]? extensions=null,bool top=false,
            string? prefix=null,string? marker=null,string reason=CacheReason,int days=7,bool held=false,string? id=null)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) return;
            rules.Add(new(root,label,held && reason==CacheReason ? Shared : reason,extensions)
            {
                Id=id ?? "extra."+label,Group=group,Owners=owner,LockPath=marker,MinDays=days,TopOnly=top,
                Prefix=prefix,Access=held ? RuleAccess.AnalyzeOnly : RuleAccess.Confirm,Impact=Impact.Confirm
            });
        }
        void Leaves(string root,string group,string label,string owners,string[] leaves,string? marker=null)
        {
            foreach (string leaf in leaves) Add(Path.Combine(root,leaf),group,label+" "+leaf,owners,marker:marker);
        }
        void Logs(string root,string label,string owner,string group=Apps) =>
            Add(root,group,label,owner,[".log",".etl"],reason:LogReason);
        IEnumerable<string> Subfolders(string root,string glob="*")
        {
            token.ThrowIfCancellationRequested();
            if (!Folder(root)) yield break;
            foreach (var dir in Children(new(root),token).OfType<DirectoryInfo>())
                if ((dir.Attributes&FileInventory.Skip)==0 &&
                    System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(glob,dir.Name,true) &&
                    !ProtectedPaths.Contains(dir.FullName,new(root,"","")) && Folder(dir.FullName))
                    yield return dir.FullName;
        }
        void Reports(string root,string group)
        {
            foreach (var name in new[]{"ReportArchive","ReportQueue"})
            {
                string dir=Path.Combine(root,@"Microsoft\Windows\WER",name);
                Add(dir,group,"Windows 錯誤報告","WerFault|WerFaultSecure|wermgr",
                    [".wer",".dmp",".mdmp",".hdmp",".log",".etl",".cab"],reason:LogReason,id:"extra.wer");
            }
        }
        Reports(local,"使用者");
        Add(roaming,"使用者","使用者記錄",extensions:[".log"],top:true,reason:LogReason);
        Add(L("Temp"),"使用者","安裝記錄","msiexec",[".log"],prefix:"MSI",reason:LogReason,days:30);
        Add(L("SquirrelTemp"),"使用者","Squirrel 安裝暫存",held:true,reason:"Squirrel 可能仍需安裝或修復檔案。請在原程式完成更新。");
        if (options.Electron)
        {
            foreach (var updater in Subfolders(local,"*-updater"))
            {
                string app=Path.GetFileName(updater)[..^8];
                if (app.Length==0) continue;
                string pending=Path.Combine(updater,"pending");
                if (Folder(pending))
                    Add(updater,"使用者","Electron 等待更新",held:true,reason:"有待處理的更新。請先在原程式完成更新，再重新掃描。");
                else if (!ProtectedPaths.NoRead(pending) && FileIdentity.Read(Path.Combine(updater,"installer.exe"))!=null)
                    Add(updater,"使用者","Electron 已下載安裝檔",app+"|electron|Update",[".exe"],top:true,
                        reason:"只回收已安裝版本的更新快取。下次更新可能須下載完整安裝檔。",id:"extra.electron",days:30);
            }
        }
        if (options.AI)
            foreach (string editor in new[]{"Cursor","Windsurf","Kiro","CodeBuddy"})
            foreach (string build in Subfolders(R(editor+@"\CachedData")))
            {
                string revision=Path.GetFileName(build);
                if (revision.Length==40 && revision.All(char.IsAsciiHexDigit))
                    Add(build,"AI 開發工具",editor+" 編譯快取",editor,[".code"],top:true,id:"extra.ai",
                        reason:"此版本的程式碼快取可離線重建，下次啟動可能較慢。");
            }
        if (options.Packages)
            foreach (var name in new[]{".conda","anaconda3","miniconda3"})
                Add(P(name+@"\pkgs"),Dev,"Conda 套件封存","conda|mamba|micromamba|python|pythonw",
                    [".conda",".bz2"],top:true,reason:"套件封存可能供離線安裝，下次使用須下載。保留已解壓的套件。",
                    days:30,id:"extra.conda");
        foreach (string leaf in new[]{@"Microsoft\DirectX Shader Cache","VulkanCache"})
            Add(L(leaf),"顯示卡",leaf,reason:"著色器需重新編譯，下次啟動遊戲可能暫時卡頓。");

        foreach (var (path,owner) in new (string,string)[]
        {
            (@"Google\Chrome","chrome"),(@"Google\Chrome Beta","chrome"),(@"Google\Chrome SxS","chrome"),
            (@"Microsoft\Edge","msedge"),(@"Microsoft\Edge Beta","msedge"),(@"Microsoft\Edge Dev","msedge"),
            (@"BraveSoftware\Brave-Browser","brave"),("Vivaldi","vivaldi"),(@"360Chrome\Chrome","360chrome"),
            ("Quark","quark"),("BrowserOS","chrome")
        })
        {
            string root=L(path+@"\User Data"),marker=Path.Combine(root,"lockfile");
            string name=Path.GetFileName(path);
            bool stable=path is @"Google\Chrome" or @"Microsoft\Edge" or @"BraveSoftware\Brave-Browser" or "Vivaldi";
            foreach (var dir in Subfolders(root))
            {
                string user=Path.GetFileName(dir);
                if (!RuleCatalog.ChromiumProfile(user))
                {
                    // A cache leaf alone cannot authenticate a custom profile.
                    // Never inspect preferences, cookies or the cache contents.
                    if(!options.Overlaps(dir) && !Shader.Contains(user,StringComparer.OrdinalIgnoreCase) &&
                        Folder(Path.Combine(dir,@"Cache\Cache_Data")))
                        Add(dir,Browser,name+" 其他設定檔",held:true,
                            reason:"非標準設定檔，無法核對快取範圍。請在瀏覽器內清除快取。");
                    continue;
                }
                Leaves(dir,Browser,name,owner,stable ? Chromium : Dawn,marker);
            }
            if (name is not ("Brave-Browser" or "Vivaldi"))
                Leaves(root,Browser,name,owner,name=="Edge" ? ["ShaderCache"] :
                    owner is "360chrome" or "quark" ? Shader : ["ShaderCache","GrShaderCache"],marker);
        }
        foreach (var dir in Subfolders(R(@"Mozilla\Firefox\Profiles")))
            Leaves(dir,Browser,"Firefox","firefox",["shader-cache"],Path.Combine(dir,"parent.lock"));

        foreach (string name in new[]{"Cursor","Windsurf","Obsidian","Notion","Kiro","CodeBuddy"})
            Leaves(R(name),Apps,name,name,Chromium);
        Leaves(R(@"vesktop\sessionData"),Apps,"Vesktop","vesktop",Chromium);
        Leaves(R("Qoder"),Apps,"Qoder","Qoder|Qoder IDE",[..Chromium,"CachedData"]);
        Leaves(R("Trae"),Apps,"Trae","Trae",[..Dawn,"CachedData"]);
        Leaves(R("QQ"),Apps,"QQ","QQ",["Cache","Code Cache"]);
        foreach (string app in new[]{"discordptb","discordcanary","t3code-v2"})
            Leaves(R(app),Apps,app,app=="t3code-v2" ? "T3 Code (Beta)" : app,[..Dawn,"ShaderCache","GrShaderCache"]);
        foreach (var part in Subfolders(R(@"t3code-v2\Partitions"),"t3code-preview-*"))
            Leaves(part,Apps,"T3 Code","T3 Code (Beta)",["Cache","Code Cache"]);
        foreach (var (path,owner) in new[]{("LarkShell","Feishu"),("LarkInternational","Lark")})
        {
            Leaves(R(path),Apps,owner,owner,Shader);
            foreach (var container in new[]{"aha","iron"})
            foreach (var user in Subfolders(Path.Combine(R(path),container,"users")))
            foreach (var account in Subfolders(user,"profile_*"))
            {
                Leaves(account,Apps,owner,owner,Dawn);
                foreach (var part in Subfolders(Path.Combine(account,"Partitions")))
                    Leaves(part,Apps,owner,owner,Dawn);
            }
        }
        foreach (var app in new[]{"JianyingPro","CapCut"})
            Leaves(L(app+@"\User Data\CEF"),Apps,app,app,
                [@"Cache\Cache",@"Cache\Code Cache",@"Cache\GPUCache",@"Cache\DawnCache",..Shader]);
        Logs(L(@"Tencent\Wemeet\logs"),"騰訊會議記錄","wemeetapp");
        Logs(R(@"BaiduYunGuanjia\logs"),"百度網盤記錄","BaiduNetdisk");
        Logs(L(@"Docker\log"),"Docker 記錄","Docker Desktop|com.docker.backend");
        Logs(R(@"Kingsoft\office6\log"),"WPS 記錄","wps|et|wpp");
        const string office="WINWORD|EXCEL|POWERPNT|OUTLOOK";
        Add(L(@"Microsoft\Office\16.0\Wef"),Apps,"Office 增益集",office);
        Add(L(@"Microsoft\Outlook\Offline Address Books"),Apps,"Outlook 離線通訊錄",held:true,reason:"離線時仍需使用通訊錄。請在 Outlook 管理下載內容。");
        foreach (var name in new[]{"Templates","Word","Excel","PowerPoint"})
            Add(R(@"Microsoft\"+name),Apps,"Office 暫存",office,[".tmp"],top:true,reason:LogReason);
        Logs(L(@"Microsoft\OneDrive\setup\logs"),"OneDrive 記錄","OneDrive|OneDriveSetup");
        Logs(L(@"Google\DriveFS\Logs"),"Google Drive 記錄","GoogleDriveFS");
        Add(L(@"Google\DriveFS"),Apps,"Google Drive 暫存","GoogleDriveFS",[".tmp"],top:true,reason:LogReason);
        const string adobe="Photoshop|AfterFX|Adobe Premiere Pro|Adobe Media Encoder|Audition|Illustrator|Lightroom";
        Leaves(R(@"Adobe\Common"),Apps,"Adobe",adobe,["Media Cache Files","Peak Files"]);
        foreach (var app in Subfolders(L("Adobe"))) Leaves(app,Apps,"Adobe",adobe,["Cache",@"CameraRaw\Cache"]);
        foreach (var location in new[]{L("Autodesk"),R("Autodesk")})
        foreach (var app in Subfolders(location))
            Leaves(app,Apps,"Autodesk","acad|Revit|maya|3dsmax|Inventor|Fusion360",["Cache"]);

        foreach (var tool in new[]{"node-gyp","electron"})
            Leaves(L(tool),Dev,tool,"node|electron",["Cache"]);
        Add(L(@"Microsoft\TypeScript"),Dev,"TypeScript","Code|Code - Insiders|Cursor|Windsurf|VSCodium|Zed|Trae|devenv|node");
        Leaves(L(@"pypoetry\Cache"),Dev,"Poetry","python|pythonw|poetry",["artifacts","cache"]);
        Add(P(@".pyenv\cache"),Dev,"pyenv","python|pythonw|pyenv");
        foreach (var name in new[]{".conda","anaconda3","miniconda3"})
            Add(P(name+@"\pkgs"),Dev,"Conda 暫存","conda|python|pythonw",[".tmp"],top:true,reason:LogReason);
        foreach (var dir in Subfolders(L(@"Microsoft\MSBuild"),"*temp*"))
            Add(dir,Dev,"MSBuild 暫存","devenv|dotnet|MSBuild");
        Add(P(@".rustup\downloads"),Dev,"Rustup 下載","rustup|cargo|rustc|rust-analyzer");
        Add(P(@".hex\cache"),Dev,"Hex","mix|erl|elixir");
        Add(P(@".stack\snapshots"),Dev,"Stack 暫存","stack|ghc",[".tmp"],reason:LogReason);
        Add(P(@".opam\download-cache"),Dev,"Opam","opam");
        foreach (var dir in Subfolders(P(@".opam\repo"),"*cache*")) Add(dir,Dev,"Opam","opam");
        Logs(R(@"gcloud\logs"),"gcloud 記錄","gcloud|python",Dev);
        foreach (var name in new[]{"Code","Code - Insiders"})
            Leaves(R(name),Dev,name,name,[..Chromium,"CachedData","CachedExtensions","CachedExtensionVSIXs"]);
        Add(L(@"Microsoft\vscode-cpptools"),Dev,"VS Code C++","Code|Code - Insiders|cpptools");
        foreach (var root in new[]{local,roaming})
        {
            Add(Path.Combine(root,@"Zed\cache"),Dev,"Zed","Zed");
            Add(Path.Combine(root,@"Sublime Text\Cache"),Dev,"Sublime Text","sublime_text|plugin_host");
        }
        Add(R(@".atom\compile-cache"),Dev,"Atom","atom");
        foreach (var dir in Subfolders(L(@"Microsoft\VisualStudio")))
            Leaves(dir,Dev,"Visual Studio","devenv",["ComponentModelCache","ImageCache"]);
        foreach (var dir in Subfolders(L("JetBrains")))
            Leaves(dir,Dev,"JetBrains","idea64|idea|pycharm64|webstorm64|rider64|clion64|goland64|phpstorm64|"+
                "rubymine64|datagrip64|dataspell64|rustrover64|mps64|gateway64|jetbrains_client64|studio64",["caches","index"]);
        // Package managers, offline stores and executable releases can be shared
        // across projects. Keep these roots held. Only separately verified files
        // can be offered by the explicit developer cache option.
        foreach (var path in new[]{P(@".nuget\packages"),P(@"go\pkg\mod\cache"),L("go-build"),L(@"uv\cache"),
            L(@"mise\cache"),R(@"terraform.d\plugin-cache"),R("GitHub CLI"),P(@".local\share\claude\versions"),
            P(@".codex\packages\standalone"),L("cursor-agent"),L(@"copilot\pkg\win32-x64"),L(@"copilot\pkg\win32-arm64")})
            Add(path,Dev,Path.GetFileName(path),held:true);

        Add(L(@"Steam\htmlcache"),Game,"Steam","steam|steamwebhelper");
        foreach (var dir in Subfolders(L(@"EpicGamesLauncher\Saved"),"webcache*"))
            Add(dir,Game,"Epic Games","EpicGamesLauncher");
        Logs(L(@"EpicGamesLauncher\Saved\Logs"),"Epic Games 記錄","EpicGamesLauncher",Game);
        const string ea="EADesktop|EABackgroundService|Origin";
        foreach (var dir in Subfolders(L(@"Electronic Arts\EA Desktop\CEF")))
            Leaves(Path.Combine(dir,@"EADesktop\BrowserCache"),Game,"EA",ea,[..Chromium,"DawnCache"]);
        foreach (var dir in Subfolders(R("Origin"))) Leaves(dir,Game,"Origin",ea,["cache"]);
        const string ubi="upc|UbisoftConnect";
        string ubisoft=L(@"Ubisoft Game Launcher\cache\http2");
        Leaves(Path.Combine(ubisoft,"Default"),Game,"Ubisoft",ubi,Dawn);
        Leaves(ubisoft,Game,"Ubisoft",ubi,Shader);
        Logs(L(@"Ubisoft Game Launcher\logs"),"Ubisoft 記錄",ubi,Game);
        Add(L(@"Battle.net\Cache"),Game,"Battle.net","Battle.net|Agent");
        foreach (var dir in Subfolders(L(@"Battle.net\BrowserCaches")))
            Leaves(dir,Game,"Battle.net","Battle.net|Agent",[..Chromium,"DawnCache"]);
        Logs(L(@"Battle.net\Logs"),"Battle.net 記錄","Battle.net|Agent",Game);

        if (media)
        {
            void Recordings(string path,string owner,string[] types,bool top=false) =>
                Add(path,MediaCategory,Path.GetFileName(path),owner,types,top,reason:MediaReason,days:90);
            string[] types=[".mp4",".mkv",".avi",".mov",".wmv",".webm",".png",".jpg",".jpeg",".bmp",".gif"];
            foreach (string name in new[]{"NVIDIA","ShadowPlay","GeForce Experience","Radeon ReLive","AMD",
                "Radeon","Captures","Medal","Overwolf","Outplayed"})
                Recordings(P(@"Videos\"+name),"NVIDIA Share|RadeonSoftware|GameBar|Medal|Overwolf|Outplayed",types,name=="Captures");
            Recordings(P(@"Pictures\Steam Screenshots"),"steam",[".jpg"]);
            Recordings(P(@"Videos\OBS"),"obs64|obs32",[".mp4",".mkv",".flv",".mov",".ts"]);
            foreach (var dir in Subfolders(L("Packages"),"Microsoft.XboxGamingOverlay_*"))
                Recordings(Path.Combine(dir,@"LocalState\GameDVR"),"GameBar",[".mp4",".png"]);
            Recordings(L(@"FortniteGame\Saved\Demos"),"FortniteClient-Win64-Shipping",[".replay"]);
            Recordings(P(@"Documents\League of Legends\Replays"),"LeagueClient|League of Legends",[".rofl"]);
            Recordings(P(@"Documents\My Games\Rocket League\TAGame\Demos"),"RocketLeague",[".replay"]);
            Recordings(L(@"VALORANT\Saved\Logs"),"VALORANT",[".log"]);
            Recordings(P(@"Documents\Call of Duty\players\theatre"),"cod",[".demo",".replay"]);
            Recordings(P(@"Saved Games\Respawn\Apex\assets\temp"),"r5apex",[".tmp"]);
        }
        void AddSystem()
        {
            Reports(data,SystemCategory);
            string web=D(@"GOG.com\Galaxy\webcache");
            if(systemPath==null)
            {
                foreach (var dir in Subfolders(web))
                    Leaves(dir,SystemCategory,"GOG Galaxy","GalaxyClient",[..Chromium,"DawnCache"]);
            }
            else if(Scanner.Within(systemPath,web) && systemPath.Length>web.Length && Folder(web))
            {
                string dir=Path.Combine(web,Path.GetRelativePath(web,systemPath).Split('\\')[0]);
                if(!ProtectedPaths.Contains(dir,new(web,"","")) && Folder(dir))
                    Leaves(dir,SystemCategory,"GOG Galaxy","GalaxyClient",[..Chromium,"DawnCache"]);
            }
            Logs(D(@"GOG.com\Galaxy\logs"),"GOG Galaxy 記錄","GalaxyClient",SystemCategory);
            // LocalSweep's opt-in system extension is deliberately narrower than
            // recursively considering Windows or the servicing logs as disposable.
            rules.Add(new(Win("Temp"),"Windows 暫存",LogReason,[".tmp",".temp",".log"])
                {Group=SystemCategory,Id="windows.temp",Access=RuleAccess.Confirm,Impact=Impact.Confirm});
            Add(Win("Temp"),SystemCategory,"Windows 安裝記錄","msiexec",[".log"],prefix:"MSI",reason:LogReason,days:30);
            Add(Win(@"Logs\CBS"),SystemCategory,"已輪替的 CBS 記錄","TrustedInstaller|TiWorker",
                [".log",".cab"],top:true,prefix:"CbsPersist_",reason:LogReason,days:30);
            Add(Win(@"SoftwareDistribution\Download"),SystemCategory,"Windows Update 下載",held:true);
            if (Path.GetDirectoryName(roots.Windows) is { Length:>0 } drive)
                Add(Path.Combine(drive,@"NVIDIA\DisplayDriver"),SystemCategory,"NVIDIA 驅動程式安裝封存",held:true,reason:"可能需要這份驅動程式安裝檔來修復或回復版本，請確認安裝狀態。");
        }
        if (system) AddSystem();
        return rules.ToArray();
    }
}
