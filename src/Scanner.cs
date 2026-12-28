using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace LocalSweep;

public sealed partial class Scanner(Rule[]? rules = null, string? engine = null)
{
    private const string AnalyzerHash = "49D4363E4467EE784BC9F7AAA96CBBF62AECE4D87F34072FD00D049CF85EB85F";
    private readonly string analyzer = engine ?? Path.Combine(AppContext.BaseDirectory, "engine", "analyze.exe");
    internal RuleRoots? Locations { get; init; }
    internal Func<DirectoryInfo,IEnumerable<FileSystemInfo>> ReadDirectory { get; init; } =
        folder=>folder.EnumerateFileSystemInfos();

    public static string LocalDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':')
            throw new IOException("請選擇本機磁碟或輸入完整的本機資料夾路徑。");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (ProtectedPaths.NoRead(full)) throw new IOException("已略過同步或禁讀目錄。請選擇其他本機資料夾。");
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("僅支援本機磁碟與卸除式磁碟。");
        var chain=new Stack<DirectoryInfo>();
        for (DirectoryInfo? d = new(full); d != null; d = d.Parent) chain.Push(d);
        foreach(var d in chain)
        {
            if (!d.Exists) throw new IOException("找不到資料夾或沒有讀取權限，請重新選取。");
            if ((d.Attributes & (Skip & ~FileAttributes.System))!=0 || ProtectedPaths.SyncFolder(d.FullName))
                throw new IOException("路徑包含連結、離線或同步目錄，請改選本機實體資料夾。");
        }
        return full;
    }

    public Task<Batch> ScanAsync(string path,CancellationToken token) => ScanAsync(path,token,false);

    internal Task<Batch> ScanAsync(string path,CancellationToken token,bool deep) =>
        ScanAsync(path,token,deep,false);

    internal async Task<Batch> ScanAsync(string path, CancellationToken token,bool deep,bool previewOnly)
    {
        token.ThrowIfCancellationRequested();
        var root = await Task.Run(() => LocalDirectory(path),token).ConfigureAwait(false);
        var disk = previewOnly ? Task.FromResult<(Report? Value,string? Error)>((null,null)) :
            Capture(() => Analyze(root,token), "磁碟分析失敗，請確認分析引擎完整且目錄可讀。");
        var preview = Capture(() => Task.Run(() =>
        {
            int errors=0;
            var locations=Locations ?? RuleRoots.Current;
            var targets=rules ?? RuleCatalog.ForScope(root,locations,token,out errors);
            if (deep) targets=[..targets,..DeepRules.Discover(root,locations,token,ref errors)];
            return FindCandidates(root,targets,token,errors) with {Deep=deep};
        },token),
            "無法取得清理預覽，請檢查目錄權限。");
        await Task.WhenAll(disk,preview).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(disk.Result.Value,preview.Result.Value,disk.Result.Error,preview.Result.Error);
    }

    private static async Task<(T? Value, string? Error)> Capture<T>(Func<Task<T>> action, string message) where T : class
    {
        try { return (await action().ConfigureAwait(false),null); }
        catch (InvalidDataException e) { return (null,e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        { return (null,message); }
    }

    private async Task<Report> Analyze(string root, CancellationToken token)
    {
        // Keep the file open without write/delete sharing through launch.
        if(ProtectedPaths.NoRead(analyzer) || !FileInventory.AllowedFolder(Path.GetDirectoryName(analyzer)!) ||
           (File.GetAttributes(analyzer)&Skip)!=0) throw new IOException("無法安全讀取分析引擎。");
        using var binary = File.OpenRead(analyzer);
        var hash = await SHA256.HashDataAsync(binary, token).ConfigureAwait(false);
        if (Convert.ToHexString(hash) != AnalyzerHash)
            throw new InvalidDataException("分析引擎驗證失敗，已停止磁碟分析。請還原原版引擎。");
        // The bundled analyzer has no subtree exclusion contract. Do not pass it a mixed scope.
        if(await Task.Run(()=>NeedsProtectedScan(root,token),token).ConfigureAwait(false))
        {
            var inventory=await FileInventory.ScanAsync(root,null,token).ConfigureAwait(false);
            return new(root,inventory.Bytes,inventory.Files.Length,"partial",inventory.Children(root),
                inventory.Large(100L<<20,"",token).Select(file=>new Usage(file.Path,file.Size,false,"complete",inventory.Bytes)).ToArray());
        }
        var info = new ProcessStartInfo(analyzer)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = AppContext.BaseDirectory
        };
        info.ArgumentList.Add("--json");
        info.ArgumentList.Add(root);
        info.Environment.Remove("MO_ANALYZE_PATH");
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException();
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        finally { await Task.WhenAll(output,errors).ConfigureAwait(false); }
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException("分析引擎無法完成掃描，請確認資料夾仍可讀取。");
        return Parse(output.Result, root, token);
    }

    private static bool NeedsProtectedScan(string root,CancellationToken token)
    {
        var pending=new Stack<DirectoryInfo>();
        pending.Push(new(root));
        try
        {
            while(pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                if((directory.Attributes&(Skip & ~FileAttributes.System))!=0 ||
                    ProtectedPaths.SyncFolder(directory.FullName)) return true;
                foreach(var child in directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if((child.Attributes&(Skip & ~FileAttributes.System))!=0 || ProtectedPaths.NoRead(child.FullName))
                        return true;
                    if(child is DirectoryInfo folder) pending.Push(folder);
                }
            }
            return false;
        }
        catch(Exception e) when(FileInventory.ReadFailure(e)) { return true; }
    }

    public static Report Parse(string json, string root, CancellationToken token = default)
    {
        static InvalidDataException Malformed() => new("分析結果格式或路徑不符，請重新掃描。");
        static string Status(JsonElement obj) => obj.TryGetProperty("scan_status",out var value)
            && value.GetString() is string state && state is "complete" or "partial" or "unavailable" ? state : throw Malformed();
        static long Number(JsonElement obj, string name) => obj.TryGetProperty(name,out var value)
            && value.TryGetInt64(out var n) && n >= 0 ? n : throw Malformed();
        using var doc = JsonDocument.Parse(json);
        var top = doc.RootElement;
        if (!top.TryGetProperty("overview",out var overview) || overview.ValueKind != JsonValueKind.False ||
            !top.TryGetProperty("path",out var path) || !string.Equals(root,path.GetString(),StringComparison.OrdinalIgnoreCase)
            || !top.TryGetProperty("entries",out var entries)) throw Malformed();
        long total = Number(top,"total_size");
        long count = top.TryGetProperty("total_files",out _) ? Number(top,"total_files") : 0;
        Usage[] ReadRows(JsonElement data, bool large)
        {
            var items = new List<Usage>();
            foreach (var row in data.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (!row.TryGetProperty("path",out var p) || p.GetString() is not string file
                    || !Path.IsPathFullyQualified(file) || !Within(Path.GetFullPath(file),root)
                    || (!large && !string.Equals(Path.GetDirectoryName(file),root,StringComparison.OrdinalIgnoreCase)))
                    throw Malformed();
                bool dir = !large && (row.TryGetProperty("is_dir",out var kind) ? kind.GetBoolean() : throw Malformed());
                items.Add(new(file,Number(row,"size"),dir,large ? "complete" : Status(row),total));
            }
            return items.OrderByDescending(i=>i.Size).ThenBy(i=>i.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return new(root,total,count,Status(top),ReadRows(entries,false),
            top.TryGetProperty("large_files",out var big) ? ReadRows(big,true) : []);
    }
}
