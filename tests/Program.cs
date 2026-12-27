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
var rules = new[]{new Rule(cache, "測試暫存","建立與修改均已超過七天")};
var scanner = new Scanner(rules);
var failed = 0;
void Check(string name, bool ok)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) failed++;
}
string[] Snapshot() => Directory.EnumerateFiles(basePath, "*", SearchOption.AllDirectories).Order()
    .Select(p => $"{p}|{File.GetCreationTimeUtc(p).Ticks}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}").ToArray();
var before = Snapshot();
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
if (args.Contains("--ui")) Check("app.gui window flow", WindowChecks.Run(basePath, scanner, root, cache));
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
