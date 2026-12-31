using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using LocalSweep;

var basePath = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "checks", Guid.NewGuid().ToString("N")))).FullName;
string Folder(string s) => Directory.CreateDirectory(Path.Combine(basePath, s)).FullName;
void FileOf(string path, int size, int created, int modified)
{
    File.WriteAllBytes(path, new byte[size]);
    File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-created));
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-modified));
}
var root = Folder("含 空格 & 中文");
var dir = Folder(@"含 空格 & 中文\子目錄");
var empty = Folder("empty");
FileOf(Path.Combine(dir,"old.tmp"),300,12,9);
FileOf(Path.Combine(root,"small.bin"),100,10,10);
var cache = Folder("Temp");
var sub = Folder(@"Temp\sub");
FileOf(Path.Combine(sub,"old.tmp"),300,9,10);
FileOf(Path.Combine(cache,"copy.tmp"),50,1,10);
FileOf(Path.Combine(cache,"recent.tmp"),40,10,1);
FileOf(Path.Combine(cache,"old.tmp"),100,9,10);
FileOf(Path.Combine(Folder("TempOld"),"other.tmp"),7,12,12);
var rules = new[]{new Rule(cache, "測試暫存","暫存資料可能仍在使用。",[".tmp"])};
var scanner = new Scanner(rules);
if (args.Contains("--workspace-only")) return WindowChecks.Run(basePath,scanner,root,cache) ? 0 : 1;
var failed = 0;
void Check(string name, bool ok)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) failed++;
}
ProjectCapacityChecks.Run(basePath,Check);
if(args.Contains("--capacity-only")) return failed==0 ? 0 : 1;
await ProjectGroupChecks.Run(basePath,Check);
if(args.Contains("--projects-only")) return failed==0 ? 0 : 1;
InstallFootprintChecks.Run(basePath,Check);
InstallationSizeChecks.Run(Check);
if(args.Contains("--sizes-only")) return failed==0 ? 0 : 1;
RemovalAdvisoryChecks.Run(Check);
await InstallerGateChecks.Run(Check);
if(args.Contains("--compatibility-only")) return failed==0 ? 0 : 1;
DiskReceiptChecks.Run(Check);
DiagnosisChecks.Core(Check);
await DiagnosisChecks.Sequence(Check);
if(args.Contains("--diagnosis-only")) return failed==0 ? 0 : 1;
AiReleaseChecks.Run(basePath,Check);
if(args.Contains("--ai-releases-only")) return failed==0 ? 0 : 1;
await ParityMaintenanceChecks.Run(basePath,Check);
if(args.Contains("--parity-maintenance-only")) return failed==0 ? 0 : 1;
// Keep the full SHA-512 fixture below MAX_PATH even in the longer Actions checkout.
var nodeRoot=Path.GetFullPath(Path.Combine("artifacts","node",Path.GetRandomFileName()));
if(Path.Exists(nodeRoot)) throw new IOException("Node test directory already exists.");
await NodeCacheChecks.Run(nodeRoot,Check);
string[] Snapshot() => Directory.EnumerateFiles(basePath, "*", SearchOption.AllDirectories).Order()
    .Select(p => $"{p}|{File.GetCreationTimeUtc(p).Ticks}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}").ToArray();
var local = Folder("isolated");
string Seed(string name, int age = 15)
{
    var path = Path.Combine(local,name);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    FileOf(path,25,age,age-1);
    return path;
}
var expected = new[] {
    Seed(@"Google\Chrome\User Data\Default\Code Cache\js\index"),
    Seed(@"Microsoft\Edge\User Data\Default\Code Cache\js\abc"),
    Seed(@"npm-cache\_logs\install.LOG"),
    Seed(@"pip\Cache\http-v2\a\b\c\d\e\abcdefffffffffffffffffffffffffffffffffffffffffffffffffff.body"),
    Seed(@"pip\Cache\wheels\pkg\abc.whl"),
    Seed(@"NuGet\v3-cache\feed\index.dat")
};
Seed(@"Google\Chrome\User Data\Default\History");
Seed(@"Microsoft\Edge\User Data\Default\Code Cache\jsOld\abc");
Seed(@"npm-cache\_logs\other.txt");
Seed(@"pip\Cache\http-v2\a\b\response.body");
Seed(@"pip\Cache\http-v2\a\diary.body");
Seed(@"pip\Cache\http-v2\fresh",3);
Seed(@"pip\Cache\wheels\project.py");
Seed(@"NuGet\v3-cache\credentials.config");
var blocked = Folder(@"isolated\Temp\system");
var nested = Path.GetDirectoryName(Seed(@"Temp\system\inside\old.tmp"))!;
File.SetAttributes(blocked,File.GetAttributes(blocked) | FileAttributes.System);
Phase18Checks.Contracts(Check);
if (args.Contains("--phase-contracts")) return failed;
await Phase18Checks.Run(basePath,Check);
ExtendedRulesChecks.Run(Check);
RemovalChecks.Run(Check);
MaintenanceChecks.Run(Check);
if(args.Contains("--phase-only")) return failed;
var before = Snapshot();
var defaults = Scanner.StandardRules();
var localRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
var isolated = new Scanner(defaults.Select(rule=>rule with {
    Root=Path.Combine(local,Path.GetRelativePath(localRoot,rule.Root)),
    LockPath=rule.LockPath==null ? null : Path.Combine(local,Path.GetRelativePath(localRoot,rule.LockPath)) }).ToArray());
var actual = (await isolated.ScanAsync(local,default)).Preview!.Items;
Check("F6 bin preserve original file identity for each scanned candidate",
    actual.Length==6 && actual.Select(c=>typeof(Candidate).GetProperty("Identity")?.GetValue(c))
        .Where(id=>id!=null).Distinct().Count()==6);
Check("rules six new cache roots and near misses", actual.Select(c=>c.Path).Order().SequenceEqual(expected.Order())
    && actual.Select(c=>c.Rule.Category).Distinct().Count()==6);
Check("rules system folder at scan entry", (await isolated.ScanAsync(blocked,default)).Preview is {Items.Length:0,Skipped:>0});
Check("rules system ancestor inside rule", (await isolated.ScanAsync(nested,default)).Preview is {Items.Length:0,Skipped:>0});
var sample = (await scanner.ScanAsync(cache,default)).Preview!;
var overlap = (await new Scanner([rules[0],rules[0] with {Root=sub}],Path.Combine(basePath,"absent.exe"))
    .ScanAsync(cache,default)).Preview!;
Check("F7.1 overlapping roots count the same path once",overlap.Items.Length==2 && overlap.Items.Sum(i=>i.Size)==400);
Check("F7.1 built-ins declare distinct stable identifiers",defaults.Select(rule=>rule.Id)
    .Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().Count()==11);
await RuleChecks.Run(sample,cache,Check);
await DeepChecks.Run(Check);
await AppsChecks.Run(Check);
await InventoryChecks.Run(Check);
await CatalogChecks.Run(Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","catalog",
    Guid.NewGuid().ToString("N")))).FullName,Check);
await ReviewChecks.Run(sample,cache,blocked,Check);
ComparisonChecks.Run(sample,cache,Check);
SimulationChecks.Run(Check);
await SimulationChecks.VerifyAsync(Check);
await ExecutionChecks.Run(sample,cache,Check);
Check("F6 native adapter implements the recycle bin contract",
    typeof(Scanner).Assembly.GetType("LocalSweep.WindowsRecycleBin")?.IsAssignableTo(typeof(IRecycleBin))==true);
var oldest = sample.Items[0];
Check("detail creation and write from same row", oldest.Created==File.GetCreationTimeUtc(oldest.Path)
    && oldest.Modified==File.GetLastWriteTimeUtc(oldest.Path) && oldest.Created!=oldest.Modified);
var review = new ReviewModel();
review.Reset(sample);
review.SetAll(review.Rows,true);
var stale = review.Rows[0];
review.Exclude(sub);
Check("sync folder exclusion and kept selection",review.Total==100 && review.SelectedSize=="100 B");
stale.Chosen=false;
stale.Chosen=true;
Check("sync stale row cannot reselect hidden item",review.SelectedSize=="100 B");
review.Restore(sub);
Check("exclude restored without auto-check",review.Total==400 && !review.Rows[0].Chosen && review.SelectedSize=="100 B");
review.Exclude(oldest.Path);
review.Exclude(sub);
review.Restore(sub);
Check("exclude overlapping file remains hidden",review.Total==100 && review.SelectedSize=="100 B");
review.Reset(null);
review.Reset(sample);
Check("session exclusion survives scan reset",review.Total==100 && review.SelectedSize=="0 B");
Check("exclude reversible",review.Restore(oldest.Path) && review.Total==400 && review.SelectedSize=="0 B");
review.Reset(new Preview([oldest,oldest with {Path=Path.Combine(cache,"subOld","old.tmp"),Size=17}],0));
review.Exclude(sub.ToUpperInvariant()+"/");
Check("exclude case, slash and sibling boundary",review.Rows is [{ File.Size:17 }]);
Check("exclude rejects duplicate",review.Exclude(sub) is { Length:>0 });
foreach (string path in new[]{@"x", @"C:relative", @"\\server\share", @"C:\temp\*", @"C:\nul:stream", @"C:\..\oops", ""})
    Check("exclude rejects invalid input "+path,review.Exclude(path) is { Length:>0 } && review.Total==17);
var fresh = new ReviewModel();
fresh.Reset(sample);
Check("session new model has no exclusions",fresh.Total==400 && fresh.SelectedSize=="0 B");
string driveRoot = Path.GetPathRoot(cache)!;
Check("exclude drive root", fresh.Exclude(driveRoot)==null && fresh.Total==0 && fresh.Hidden==2);
Check("exclude drive root restore",fresh.Restore(driveRoot) && fresh.Total==400 && fresh.Hidden==0);
Check("exclude quoted normalized path",fresh.Exclude("\""+Path.Combine(sub,"other","..")+"\"")==null && fresh.Total==100);
var unicode = new ReviewModel();
var similar = sub+"\u3000";
var pair = new Preview([oldest, oldest with {Path=Path.Combine(similar,"old.tmp"),Size=31}],0);
var literal = new ReviewModel();
literal.Reset(pair);
literal.SetAll(literal.Rows,true);
var allPaths = literal.CurrentReview;
Check("P1 literal search preserves final ideographic space",allPaths.Filter("sub\u3000") is [{Row.File.Size:31}]);
Check("P2 clear search restores both paths and subtotal",allPaths.Filter("") is [{Row.File.Size:300},{Row.File.Size:31}]
    && allPaths.Total==331 && literal.SelectedSize=="331 B");
unicode.Reset(pair);
Check("exclude quoted and plain distinct paths", unicode.Exclude(sub)==null && unicode.Exclude("\""+similar+"\"")==null && unicode.Total==0);
Check("exclude restore precise entry with ideographic space", unicode.Restore(similar) && unicode.ExcludedPaths.SequenceEqual([sub])
    && unicode.Rows is [{File.Size:31}]);
unicode = new ReviewModel();
unicode.Reset(pair);
Check("exclude detail preserves trailing ideographic space", unicode.Exclude(similar)==null && unicode.Rows is [{File.Size:300}]);
Environment.SetEnvironmentVariable("MO_ANALYZE_PATH", empty);
var a = await scanner.ScanAsync(root, default);
Console.WriteLine($"engine response: {a.Disk?.Size} B, {a.Disk?.Status}, {a.DiskError}");
Check("disk.scan real engine Unicode path, environment override ignored", a.Disk is {Size:400,Count:2,Status:"complete"} && a.Disk.Root==root);
Check("disk.usage order and shares", a.Disk?.Items is [{Name:"子目錄",IsDir:true,Size:300,Share:"75%"},{Name:"small.bin",Size:100,Share:"25%"}]);
var child = await scanner.ScanAsync(dir,default);
Check("disk.usage drill down",child.Disk?.Items is [{Name:"old.tmp",Size:300}]);
Check("disk.usage empty", (await scanner.ScanAsync(empty,default)).Disk is {Size:0, Items.Length:0});
var data = new {path=root,overview=false,scan_status="partial",total_size=0,entries=new[]{new{path=dir,name="子目錄",size=0,is_dir=true,scan_status="unavailable"}}};
Check("disk.usage missing data not complete zero",Scanner.Parse(JsonSerializer.Serialize(data),root) is {Status:"partial",Items:[{Status:"unavailable",Share:"—"}]});
bool Reject(string json)
{
    try { Scanner.Parse(json,empty); return false; } catch(InvalidDataException) { return true; }
}
Check("disk.scan wrong result root", Reject(JsonSerializer.Serialize(data)));
Check("disk.scan missing fields",Reject("{}"));
var now = DateTime.UtcNow;
Check("clean.scan 7 days boundary", !Scanner.Old(now.AddDays(-7),now.AddDays(-8),now) && Scanner.Old(now.AddDays(-7).AddTicks(-1),now.AddDays(-8),now));
var b = await scanner.ScanAsync(basePath,default);
Check("clean.scan scope, duplicate names, new copies and edits",b.Preview?.Items is [{Size:300},{Size:100}] && b.Preview.Items[0].Path == Path.Combine(sub,"old.tmp") && b.Preview.Items[1].Path == Path.Combine(cache,"old.tmp"));
Check("clean.scan inside allowed root",(await scanner.ScanAsync(sub,default)).Preview?.Items is [{Size:300}]);
Check("clean.scan sibling excluded", (await scanner.ScanAsync(Folder("TempOld"),default)).Preview?.Items.Length==0);
var selection = new Selection();
var file = new Candidate("one",300,now,rules[0]);
selection.Set(file,true);
selection.Set(file,true);
Check("clean.preview select once",selection.Bytes==300 && selection.Count==1);
selection.Set(file with {Path="two",Size=100},true);
selection.Set(file,false);
Check("clean.preview deselect",selection.Bytes==100 && selection.Count==1);
var broken = await new Scanner(rules, Path.Combine(root,"small.bin")).ScanAsync(cache,default);
Check("disk.scan invalid analyzer isolated",broken.Disk == null && broken.DiskError != null && broken.Preview?.Items.Length==2);
try {await scanner.ScanAsync(Path.Combine(root,"missing"), default); Check("disk.scan missing folder",false);}
catch (IOException) { Check("disk.scan missing folder",true); }
try {await scanner.ScanAsync(root,new CancellationToken(true)); Check("app.gui canceled",false);}
catch (OperationCanceledException) { Check("app.gui canceled",true); }
Check("app.readonly names, contents, creation and write times unchanged",before.SequenceEqual(Snapshot()));
Check("app.gui app view", typeof(MainWindow).GetMethod("InitializeComponent") != null && File.ReadAllText("src/MainWindow.xaml").Contains("清理預覽"));
if (args.Contains("--ui"))
{
    var guiScanner = new Scanner([..rules, new Rule(Path.Combine(basePath,"TempOld"),"另一分類","測試不同分類的排除。")]);
    Check("app.gui window flow", WindowChecks.Run(basePath,guiScanner,root,cache));
}
Check("app.readonly after preview", before.SequenceEqual(Snapshot()));
var tools = Path.GetFullPath(".tools");
if (Directory.Exists(Path.Combine(tools,"dotnet","sdk")))
{
    using var source = new CancellationTokenSource();
    var running = scanner.ScanAsync(tools, source.Token);
    var childPath = Path.Combine(AppContext.BaseDirectory, "engine", "analyze.exe");
    System.Diagnostics.Process? analyzer = null;
    while (!running.IsCompleted && analyzer == null)
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("analyze"))
        {
            try { if (p.MainModule?.FileName==childPath) {analyzer=p;break;} }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {}
            p.Dispose();
        }
        if (analyzer == null) await Task.Delay(1);
    }
    source.Cancel();
    try { await running; Check("disk.scan cancel active engine",false); }
    catch (OperationCanceledException) { Check("disk.scan cancel active engine",analyzer is {HasExited:true}); }
    analyzer?.Dispose();
    var retry = await scanner.ScanAsync(tools,default);
    Check("disk.usage retry after cancellation with large file",retry.Disk is {Size:>0,Large.Length:>0});
}
Console.WriteLine($"Failures: {failed}");
return failed==0 ? 0 : 1;
