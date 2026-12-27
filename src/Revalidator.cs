using System.Diagnostics;
using System.IO;

namespace LocalSweep;

public sealed record Finding(Candidate File, FileState State);

public static class Revalidator
{
    public static FileState Inspect(Candidate snapshot, string scope, DateTime now)
    {
        try
        {
            string path = snapshot.Path;
            Rule rule = snapshot.Rule;
            if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1]!=':' ||
                !string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal) ||
                !Scanner.Within(path,scope) || !Scanner.Within(path,rule.Root)) return FileState.Skipped;

            var file = new FileInfo(path);
            if (!Scanner.AllowedExtension(file,rule) || file.DirectoryName == null) return FileState.Skipped;
            if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
                return FileState.Unknown;
            if (!Scanner.AllowedAncestors(file.DirectoryName,rule)) return FileState.Skipped;

            // FileInfo caches a single metadata read. Do not use Exists: it also returns false on access errors.
            var attributes = file.Attributes;
            if (attributes == (FileAttributes)(-1))
            {
                _ = File.GetAttributes(path); // Distinguish missing from denied. A reappearing file is uncertain.
                return FileState.Unknown;
            }
            if ((attributes & Scanner.Skip) != 0) return FileState.Skipped;
            if ((attributes & FileAttributes.Directory) != 0) return FileState.Changed;
            if (file.Length != snapshot.Size || file.CreationTimeUtc != snapshot.Created ||
                file.LastWriteTimeUtc != snapshot.Modified) return FileState.Changed;
            return Scanner.Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now) ? FileState.Matched : FileState.Skipped;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return FileState.Missing; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                  or NotSupportedException or System.Security.SecurityException)
        {
            return FileState.Unknown;
        }
    }

    public static Task<Finding[]> VerifyAsync(Candidate[] files, string scope, IProgress<int>? progress, CancellationToken token)
        => Task.Run(() =>
        {
            var results = new Finding[files.Length];
            var now = DateTime.UtcNow;
            var timer = Stopwatch.StartNew();
            for (int i=0; i<files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                results[i] = new Finding(files[i],Inspect(files[i],scope,now));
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
