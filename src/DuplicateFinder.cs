using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace LocalSweep;

internal sealed record DuplicateGroup(IndexedFile[] Files,string Digest)
{
    internal long Size => Files[0].Size;
    internal long RedundantBytes => checked(Size*(Files.Length-1));

    internal TargetSpec? Review(IndexedFile candidate,IndexedFile? keeper)
    {
        if(keeper==null || candidate.Identity==keeper.Identity || candidate.Size!=keeper.Size ||
            !Files.Contains(candidate) || !Files.Contains(keeper) ||
            candidate.Path.Equals(keeper.Path,StringComparison.OrdinalIgnoreCase)) return null;
        bool Verify(CancellationToken token)=>DuplicateFinder.Verify(candidate,keeper,Digest,token);
        return new(candidate.Path,"重複檔案","保留檔案："+keeper.Path+"。只回收所選副本，兩份內容及身分須與比對時一致。",
            false,()=>Verify(default),ReviewKind.Analysis)
            { InventoryBytes=candidate.Size,VerifyPair=(path,token)=>path==candidate.Path && Verify(token) };
    }
}

internal sealed record DuplicateResult(DuplicateGroup[] Groups,int Skipped)
{
    internal long RedundantBytes => Groups.Sum(group=>group.RedundantBytes);
    internal int InventoryOnly {get;init;}
}

internal static class DuplicateFinder
{
    internal static Task<DuplicateResult> FindAsync(FileInventory inventory,long minBytes,
        IProgress<string>? progress,CancellationToken token) =>
        Task.Run(()=>new Comparison(progress,token).Find(inventory,minBytes),token);

    internal static bool Verify(IndexedFile a,IndexedFile b,string digest,CancellationToken token) =>
        new Comparison(null,token).Equal(a,b,digest);

    private sealed class Comparison(IProgress<string>? progress,CancellationToken token)
    {
        private readonly HashSet<IndexedFile> failed=[];
        private readonly byte[] first=new byte[128*1024],second=new byte[128*1024];
        private readonly Stopwatch watch=Stopwatch.StartNew();
        private int hashed;

        private void Report(string phase)
        {
            token.ThrowIfCancellationRequested();
            if (progress==null || watch.ElapsedMilliseconds<200) return;
            progress.Report($"{phase}，已雜湊 {hashed:N0} 個檔案，略過 {failed.Count:N0}");
            watch.Restart();
            token.ThrowIfCancellationRequested();
        }

        internal DuplicateResult Find(FileInventory inventory,long minimum)
        {
            progress?.Report("正在依檔案大小分組…");
            var sizes=new Dictionary<long,List<IndexedFile>>();
            int inventoryOnly=0;
            foreach (var file in inventory.Files)
            {
                token.ThrowIfCancellationRequested();
                if (file.Size<minimum || ProtectedPaths.NoRead(file.Path)) continue;
                if (ProtectedPaths.InventoryOnly(file.Path)) { inventoryOnly++;continue; }
                if (!sizes.TryGetValue(file.Size,out var bucket)) sizes.Add(file.Size,bucket=[]);
                bucket.Add(file);
            }
            var groups=new List<DuplicateGroup>();
            foreach (var bucket in sizes.Values)
            {
                token.ThrowIfCancellationRequested();
                if (bucket.Count<2) continue;
                var byHash=new Dictionary<string,List<IndexedFile>>(StringComparer.Ordinal);
                foreach (var file in bucket)
                {
                    Report("正在計算 SHA-256");
                    if (!Scanner.Within(file.Path,inventory.Root))
                    {
                        failed.Add(file);
                        continue;
                    }
                    var hash=Hash(file);
                    if (hash==null) continue;
                    if (!byHash.TryGetValue(hash,out var matches)) byHash.Add(hash,matches=[]);
                    matches.Add(file);
                }
                foreach (var (digest,matches) in byHash)
                    if (matches.Count>1) Confirm(matches,digest,groups);
            }

            // Earlier groups can change while the rest of the drive is being read.
            var current=new List<DuplicateGroup>();
            foreach (var group in groups)
            {
                var valid=new List<IndexedFile>();
                foreach (var file in group.Files)
                {
                    Report("正在重新核對檔案身分");
                    try
                    {
                        if (FileInventory.AllowedFolder(Path.GetDirectoryName(file.Path)!) &&
                            FileIdentity.Inspect(file.Path)==file) valid.Add(file);
                        else failed.Add(file);
                    }
                    catch (Exception e) when (FileInventory.ReadFailure(e)) { failed.Add(file); }
                }
                if (valid.Count>1) current.Add(new(valid.ToArray(),group.Digest));
            }
            var result=new DuplicateResult(current.OrderByDescending(g=>g.RedundantBytes).ToArray(),failed.Count)
                {InventoryOnly=inventoryOnly};
            token.ThrowIfCancellationRequested();
            return result;
        }

        private string? Hash(IndexedFile file)
        {
            try
            {
                using var stream=FileIdentity.OpenIndexed(file);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (long remaining=file.Size;remaining>0;)
                {
                    Report("正在計算 SHA-256");
                    int count=(int)Math.Min(remaining,first.Length);
                    stream.ReadExactly(first,0,count);
                    hash.AppendData(first,0,count);
                    remaining-=count;
                }
                FileIdentity.VerifyIndexed(stream,file);
                hashed++;
                return Convert.ToHexString(hash.GetHashAndReset());
            }
            catch (Exception e) when (FileInventory.ReadFailure(e))
            {
                failed.Add(file);
                return null;
            }
        }

        // Equal hashes are candidates only. Keep separate byte-equivalence classes even on collision.
        private void Confirm(List<IndexedFile> matches,string digest,List<DuplicateGroup> result)
        {
            var sets=new List<List<IndexedFile>>();
            var identities=new HashSet<FileIdentity>();
            foreach (var file in matches)
            {
                Report("正在逐位元組比對");
                if (!identities.Add(file.Identity)) { failed.Add(file); continue; }
                var group=sets.FirstOrDefault(set=>Matches(set,file));
                if (failed.Contains(file)) continue;
                if (group==null) sets.Add([file]);
                else group.Add(file);
            }
            foreach (var set in sets)
                if (set.Count>1) result.Add(new(set.ToArray(),digest));
        }

        private bool Matches(List<IndexedFile> set,IndexedFile file)
        {
            // A failed representative must not discard the other independent copies.
            while (set.Count>0 && !failed.Contains(file))
            {
                var reference=set[^1];
                if (Equal(reference,file)) return true;
                if (!failed.Contains(reference)) return false;
                set.RemoveAt(set.Count-1);
            }
            return false;
        }

        internal bool Equal(IndexedFile a,IndexedFile b,string? digest=null)
        {
            token.ThrowIfCancellationRequested();
            var reading=a;
            try
            {
                using var hash=digest==null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var left=FileIdentity.OpenIndexed(a);
                reading=b;
                using var right=FileIdentity.OpenIndexed(b);
                bool same=true;
                for (long remaining=a.Size;remaining>0 && same;)
                {
                    Report("正在逐位元組比對");
                    int count=(int)Math.Min(remaining,first.Length);
                    reading=a;
                    left.ReadExactly(first,0,count);
                    reading=b;
                    right.ReadExactly(second,0,count);
                    same=first.AsSpan(0,count).SequenceEqual(second.AsSpan(0,count));
                    hash?.AppendData(first,0,count);
                    remaining-=count;
                }
                FileIdentity.VerifyIndexed(right,b);
                reading=a;
                FileIdentity.VerifyIndexed(left,a);
                return same && (hash==null || Convert.ToHexString(hash.GetHashAndReset())==digest);
            }
            catch (Exception e) when (FileInventory.ReadFailure(e))
            {
                failed.Add(reading);
                return false;
            }
        }
    }
}
