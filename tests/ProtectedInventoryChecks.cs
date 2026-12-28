using System.IO;
using LocalSweep;

internal static class ProtectedInventoryChecks
{
    internal static async Task Run(string area,Func<string,byte[],string> seed,Action<string,bool> check)
    {
        string[] cloud=["OneDrive","OneDrive - Work","Dropbox","Dropbox (Team)","Google Drive","GoogleDrive"];
        string[] reserved=[@"vm\disk.vhd",@"vm\WSL.VHDX",@"vm\old.avhdx",@"vm\disk.vmdk",@"vm\disk.qcow2",
            @"ai\local.gguf",@"ai\local.safetensors",@"ai\local.onnx",@".ollama\models\blobs\sha256-a",
            @".lmstudio\models\family\part.bin",@".cache\huggingface\hub\model.bin"];
        string root=Path.Combine(area,"guard");
        string Make(string rel)=>seed(Path.Combine("guard",rel),[1,2,3]);
        var hidden=cloud.Select(name=>Make(Path.Combine(name,"old.tmp"))).ToArray();
        var disks=reserved.Select(Make).ToArray();
        string copy=Make(@"OneDriveBackup\duplicate.bin"), keep=Make(@"Preferred\original.bin");
        var visited=new List<string>();
        IEnumerable<FileSystemInfo> Read(DirectoryInfo dir)
        {
            visited.Add(dir.FullName);
            return dir.EnumerateFileSystemInfos();
        }
        var scan=await FileInventory.ScanAsync(root,null,default,Read);
        check("C19 protected roots never enumerated, similarly named local sibling retained",
            hidden.All(path=>!visited.Contains(Path.GetDirectoryName(path)!) && scan.Files.All(f=>f.Path!=path)) &&
            scan.Files.Any(f=>f.Path==copy));
        check("C19 direct cloud entries excluded before opening",
            hidden.All(path=>FileIdentity.Inspect(path)==null && FileIdentity.Read(path)==null && !FileIdentity.Available(path)));
        check("C19 offline and recall flags also excluded from cleanup",
            (Scanner.Skip&(FileAttributes)0x00441000)==(FileAttributes)0x00441000);
        var rules=new Scanner([new(root,"清理","")]) { ReadDirectory=Read };
        visited.Clear();
        var report=await rules.ScanAsync(root,default);
        check("C19 cleanup excludes synced trees before enumeration, disk totals exclude protected data",
            hidden.All(path=>!visited.Contains(Path.GetDirectoryName(path)!)) &&
            report.Disk?.Size==(reserved.Length+2)*3 && report.Disk.Status=="partial");
        bool Reject(TargetSpec target)
        {
            try { ScopeProof.Capture(target,new(),default); return false; }
            catch(IOException) { return true; }
        }
        TargetSpec Spec(string path,bool dir)=>new(path,"測試","",dir,()=>true,ReviewKind.Project);
        check("C19 disk and AI assets are metadata-only in every scope, including their parent",
            disks.All(path=>scan.Files.Any(f=>f.Path==path) && !FileIdentity.Available(path) &&
                ProtectedPaths.Contains(path,new(root,"","")) && Reject(Spec(path,false)) &&
                Reject(Spec(Path.GetDirectoryName(path)!,true))) && !Reject(Spec(copy,false)));
        var result=await DuplicateFinder.FindAsync(scan,0,null,default);
        var group=result.Groups.Single(g=>g.Files.Any(f=>f.Path==copy));
        check("C19 metadata-only items never join byte comparison",result.Groups.Length==1 && group.Files.Length==2);
        var candidate=group.Files.Single(f=>f.Path==copy);
        var original=group.Files.Single(f=>f.Path==keep);
        TargetSpec? Select(IndexedFile? primary)=>group.Review(candidate,primary);
        var selected=Select(original);
        check("D19 require a different keeper from this group and name both in the review",
            selected?.Path==copy && selected.Reason.Contains(keep) && Select(candidate)==null && Select(null)==null &&
            Select(original with {Path=disks[0]})==null);
        var proof=selected==null ? null : ScopeProof.Capture(selected,new(),default);
        check("D19 a stale or altered pair cannot be rebound to the keeper",
            selected!=null && Reject(selected with {Path=keep}));
        var keepFolder=Path.GetDirectoryName(keep)!;
        check("C19 add a nonstandard sync location in memory",ProtectedPaths.AddNoRead(keepFolder)==null);
        try
        {
            visited.Clear();
            var filtered=await FileInventory.ScanAsync(root,null,default,Read);
            var stale=await DuplicateFinder.FindAsync(scan,0,null,default);
            check("C19 manual root excluded without enumeration or using stale duplicate results",
                !visited.Contains(keepFolder) && filtered.Files.All(f=>f.Path!=keep) && stale.Groups.Length==0 &&
                selected!=null && Reject(selected) && proof!=null && !proof.At(copy,true));
        }
        finally { ProtectedPaths.RemoveNoRead(keepFolder); }
        check("C19 removing a manual root restores only ordinary local paths",
            !ProtectedPaths.NoRead(keep) && ProtectedPaths.NoRead(hidden[0]) && proof?.At(copy,true)==true);
        if(selected!=null)
        {
            DuplicateGuardChecks.Callback(selected,check);
            using var stop=new CancellationTokenSource();
            bool CancelPair(string path,CancellationToken token)
            {
                if(token.CanBeCanceled)
                {
                    stop.Cancel();
                    token.ThrowIfCancellationRequested();
                }
                return true;
            }
            var pending=ScopeProof.Capture(selected with {VerifyPair=CancelPair},new(),default);
            var bin=new TestBin();
            var order=CleanupExecution.Reviewed([pending]);
            order.ConfirmExtra();
            var reportAfterCancel=await order.RunAsync(bin,null,stop.Token);
            check("D19 forward cancellation to proof.Current before dispatch",
                bin.Calls.Count==0 && reportAfterCancel.Canceled && reportAfterCancel.Count(Outcome.NotStarted)==1);
        }
        void Change(IndexedFile file)
        {
            File.WriteAllBytes(file.Path,[1,2,4]);
            File.SetLastWriteTimeUtc(file.Path,file.Modified);
        }
        using(File.Open(keep,FileMode.Open,FileAccess.Read,FileShare.None))
            check("D19 locked keeper cannot be reviewed",selected!=null && Reject(selected));
        Change(original);
        check("D19 reject same-size same-mtime edit to keeper at review and execution",
            selected!=null && Reject(selected) && proof!=null && !proof.At(copy,true));
        if(proof!=null)
        {
            var bin=new TestBin();
            var order=CleanupExecution.Reviewed([proof]);
            order.ConfirmExtra();
            var receipt=await order.RunAsync(bin,null,default);
            check("D19 changed keeper blocks dispatch before the bin",
                bin.Calls.Count==0 && receipt.Count(Outcome.Skipped)==1);
        }
        Change(candidate);
        check("D19 changing both files to identical new bytes invalidates the original result",
            selected!=null && Reject(selected) && proof!=null && !proof.At(copy,true));
    }
}
