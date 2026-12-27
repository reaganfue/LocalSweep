using System.IO;

namespace LocalSweep;

public sealed partial class Scanner
{
    internal const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System;

    public static bool Old(DateTime created, DateTime modified, DateTime now)
    {
        DateTime end = now.AddDays(-7);
        return created > DateTime.FromFileTimeUtc(0) && modified > DateTime.FromFileTimeUtc(0)
            && created < end && modified < end;
    }

    internal static bool Within(string path, string parent)
    {
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }

    public static Rule[] StandardRules()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) throw new IOException();
        return [
            new(Path.Combine(local,"Temp"),"使用者暫存","暫存或記錄檔，仍可能由應用程式使用。",[".tmp",".temp",".log"]) { Impact=Impact.Confirm },
            new(Path.Combine(local,"CrashDumps"),"錯誤傾印","應用程式當機時產生，可能仍有診斷用途。",[".dmp"]) { Impact=Impact.Preserve },
            new(Path.Combine(local,"D3DSCache"),"DirectX 快取","著色器快取，之後可能需要重新編譯。") { Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Google\Chrome\User Data\Default\Cache\Cache_Data"),"Chrome 快取","預設設定檔的網頁快取，之後可能需要重新下載。") { Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Microsoft\Edge\User Data\Default\Cache\Cache_Data"),"Edge 快取","預設設定檔的網頁快取，之後可能需要重新下載。") { Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Google\Chrome\User Data\Default\Code Cache\js"),"Chrome 程式碼快取","Chrome 預設設定檔的 JavaScript 快取，下次瀏覽時可能需要重新編譯。") { Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Microsoft\Edge\User Data\Default\Code Cache\js"),"Edge 程式碼快取","Edge 預設設定檔的 JavaScript 快取，下次瀏覽時可能需要重新編譯。") { Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"npm-cache\_logs"),"npm 日誌","npm 操作記錄，排查套件安裝錯誤時可能需要保留。",[".log"]) { Impact=Impact.Preserve },
            new(Path.Combine(local,@"pip\Cache\http-v2"),"pip 下載快取","pip 的 HTTP 回應快取，離線安裝時可能需要保留。") { Impact=Impact.Confirm },
            new(Path.Combine(local,@"pip\Cache\wheels"),"pip 套件快取","已建置的 Python 套件，下次安裝時可能需要重新建置。",[".whl"]) { Impact=Impact.Confirm },
            new(Path.Combine(local,@"NuGet\v3-cache"),"NuGet 快取","NuGet 的套件來源快取，下次還原套件時可能需要連線。",[".dat"]) { Impact=Impact.Confirm }
        ];
    }

    internal static bool AllowedExtension(FileInfo file, Rule rule) =>
        rule.Extensions == null || rule.Extensions.Contains(file.Extension,StringComparer.OrdinalIgnoreCase);

    internal static bool AllowedAncestors(string directory, Rule rule)
    {
        // Inspect from the drive down. A drive root may itself be marked System.
        var chain = new Stack<DirectoryInfo>();
        for (DirectoryInfo? d = new(directory); d != null; d = d.Parent) chain.Push(d);
        foreach (var folder in chain)
        {
            var mask = Within(folder.FullName,rule.Root) ? Skip : FileAttributes.ReparsePoint;
            if ((File.GetAttributes(folder.FullName) & mask) != 0) return false;
        }
        return true;
    }

    private static Preview FindCandidates(string scope, Rule[] targets, CancellationToken token)
    {
        DateTime now = DateTime.UtcNow;
        var items = new List<Candidate>();
        int skipped = 0, readErrors = 0;
        foreach (var rule in targets)
        {
            token.ThrowIfCancellationRequested();
            string? start = Within(scope,rule.Root) ? scope : Within(rule.Root,scope) ? rule.Root : null;
            if (start == null) continue;
            try
            {
                if (!AllowedAncestors(start,rule)) { skipped++; continue; }
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { continue; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { skipped++; readErrors++; continue; }

            var todo = new Stack<DirectoryInfo>();
            todo.Push(new(start));
            while (todo.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((File.GetAttributes(dir.FullName) & Skip) != 0) { skipped++; continue; }
                    foreach (var entry in dir.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if ((entry.Attributes & Skip) != 0)
                        { skipped++; continue; }
                        if (entry is DirectoryInfo child) { todo.Push(child); continue; }
                        if (entry is FileInfo file && Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now)
                            && AllowedExtension(file,rule))
                            items.Add(new(file.FullName,file.Length,file.LastWriteTimeUtc,rule)
                            {
                                Created = file.CreationTimeUtc,
                                Identity = FileIdentity.Read(file.FullName)
                            });
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; readErrors++; }
            }
        }
        return new(items.OrderByDescending(i=>i.Size).ToArray(),skipped) { ReadErrors=readErrors };
    }
}
