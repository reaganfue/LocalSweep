using System.Diagnostics;
using System.IO;

namespace LocalSweep;

public sealed record Finding(Candidate File, FileState State, Candidate? Current = null,
                             bool? Eligible = null, string Reason = "");

public static class Revalidator
{
    public static FileState Inspect(Candidate snapshot, string scope, DateTime now) =>
        Observe(snapshot,scope,now).State;

    public static Finding Observe(Candidate snapshot, string scope, DateTime now) =>
        Observe(snapshot,scope,now,new UsageGuard());

    internal static Finding Observe(Candidate snapshot, string scope, DateTime now,UsageGuard usage)
    {
        Finding Skipped(string why) => new(snapshot,FileState.Skipped,null,false,why);
        Finding Unknown(string why) => new(snapshot,FileState.Unknown,null,null,why);
        try
        {
            string path = snapshot.Path;
            Rule rule = snapshot.Rule;
            if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1]!=':' ||
                !string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal) ||
                !Scanner.Within(path,scope) || !Scanner.Within(path,rule.Root))
                return Skipped("路徑不在原掃描範圍或規則目錄內。");

            var file = new FileInfo(path);
            if (file.DirectoryName == null)
                return Skipped("副檔名或所在位置不符合規則。");
            if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
                return Unknown("目前無法確認這個本機磁碟。");
            if (!Scanner.AllowedAncestors(file.DirectoryName,rule))
                return Skipped("上層路徑包含連結、系統或離線目錄。");
            if (!Scanner.AllowedExtension(file,rule)) return Skipped("檔名或專案來源已不符合規則。");
            if (rule.DeepRoots is { } locations && !DeepRules.Matches(snapshot,locations))
                return Skipped("專案標記或下載位置已變更，請重新掃描。");

            // FileInfo caches a single metadata read. Do not use Exists: it also returns false on access errors.
            var attributes = file.Attributes;
            if (attributes == (FileAttributes)(-1))
            {
                _ = File.GetAttributes(path); // Distinguish missing from denied. A reappearing file is uncertain.
                return Unknown("取得屬性期間檔案狀態改變，請再次核對。");
            }
            if ((attributes & Scanner.Skip) != 0) return Skipped("已是連結、系統或離線項目。");
            if ((attributes & FileAttributes.Directory) != 0)
                return new(snapshot,FileState.Changed,null,false,"原檔案位置已變成資料夾。");

            var current = new Candidate(path,file.Length,file.LastWriteTimeUtc,rule)
            {
                Created=file.CreationTimeUtc,
                Identity=snapshot.Identity==null ? null : FileIdentity.Read(path)
            };
            if (!snapshot.CanSelect) return Skipped(snapshot.Hold ?? snapshot.AccessText+"，禁止納入清理。");
            bool eligible = Scanner.Old(current.Created,current.Modified,now,rule.MinDays);
            var state = !SameAttributes(current,snapshot) ? FileState.Changed : eligible ? FileState.Matched : FileState.Skipped;
            if (state==FileState.Matched && rule.Id=="deep.installers" && InstallerEvidence.Block(current) is { } blocked)
                return Skipped(blocked);
            if (state==FileState.Matched && usage.Check(rule,path) is { } reason) return Skipped(reason);
            return new(snapshot,state,current,eligible,eligible
                ? $"建立及修改時間都已超過 {rule.MinDays} 天。"
                : $"建立或修改時間未超過 {rule.MinDays} 天，或日期無效。");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(snapshot,FileState.Missing,null,false,"檔案或所在目錄已不存在。"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                  or NotSupportedException or System.Security.SecurityException)
        {
            return Unknown("無法讀取屬性，請檢查磁碟和權限後重試。");
        }
    }

    internal static bool SameAttributes(Candidate left, Candidate right) =>
        left.Size==right.Size && left.Modified==right.Modified && left.Created==right.Created &&
        left.Identity==right.Identity;

    public static Task<Finding[]> VerifyAsync(Candidate[] files, string scope, IProgress<int>? progress, CancellationToken token)
        => Task.Run(() =>
        {
            var results = new Finding[files.Length];
            var usage=new UsageGuard();
            var now = DateTime.UtcNow;
            var timer = Stopwatch.StartNew();
            for (int i=0; i<files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                results[i] = Observe(files[i],scope,now,usage);
                if (timer.ElapsedMilliseconds >= 100 || i+1 == files.Length)
                {
                    progress?.Report(i+1);
                    timer.Restart();
                }
            }
            token.ThrowIfCancellationRequested();
            return results;
        },token);
}
