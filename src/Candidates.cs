using System.IO;

namespace LocalSweep;

public sealed partial class Scanner
{
    public static bool Old(DateTime created, DateTime modified, DateTime now)
    {
        DateTime end = now.AddDays(-7);
        return created > DateTime.FromFileTimeUtc(0) && modified > DateTime.FromFileTimeUtc(0)
            && created < end && modified < end;
    }

    private static bool Within(string path, string parent)
    {
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }

    private static Rule[] StandardRules()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) throw new IOException();
        return [
            new(Path.Combine(local,"Temp"),"使用者暫存","暫存或記錄檔，仍可能由應用程式使用。",[".tmp",".temp",".log"]),
            new(Path.Combine(local,"CrashDumps"),"錯誤傾印","應用程式當機時產生，可能仍有診斷用途。",[".dmp"]),
            new(Path.Combine(local,"D3DSCache"),"DirectX 快取","著色器快取，之後可能需要重新編譯。"),
            new(Path.Combine(local,@"Google\Chrome\User Data\Default\Cache\Cache_Data"),"Chrome 快取","預設設定檔的網頁快取，之後可能需要重新下載。"),
            new(Path.Combine(local,@"Microsoft\Edge\User Data\Default\Cache\Cache_Data"),"Edge 快取","預設設定檔的網頁快取，之後可能需要重新下載。")
        ];
    }

    private static Preview FindCandidates(string scope, Rule[] targets, CancellationToken token)
    {
        DateTime now = DateTime.UtcNow;
        var items = new List<Candidate>();
        int skipped = 0;
        foreach (var rule in targets)
        {
            token.ThrowIfCancellationRequested();
            string? start = Within(scope,rule.Root) ? scope : Within(rule.Root,scope) ? rule.Root : null;
            if (start == null) continue;
            try
            {
                // Reject linked ancestors before enumerating a known cache location.
                var chain = new Stack<DirectoryInfo>();
                for (DirectoryInfo? d = new(start); d != null; d = d.Parent) chain.Push(d);
                foreach (var folder in chain)
                    if (File.GetAttributes(folder.FullName).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException();
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { continue; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { skipped++; continue; }

            var todo = new Stack<DirectoryInfo>();
            todo.Push(new(start));
            while (todo.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (File.GetAttributes(dir.FullName).HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                    foreach (var entry in dir.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System)) != 0)
                        { skipped++; continue; }
                        if (entry is DirectoryInfo child) { todo.Push(child); continue; }
                        if (entry is FileInfo file && Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now)
                            && (rule.Extensions == null || rule.Extensions.Contains(file.Extension,StringComparer.OrdinalIgnoreCase)))
                            items.Add(new(file.FullName,file.Length,file.LastWriteTimeUtc,rule));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
            }
        }
        return new(items.OrderByDescending(i=>i.Size).ToArray(),skipped);
    }
}
