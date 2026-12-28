using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LocalSweep;

internal static class InventoryChecks
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr security);

    private sealed class CancelOnReport(CancellationTokenSource source) : IProgress<string>
    {
        public void Report(string value) => source.Cancel();
    }

    private static async Task<bool> Canceled(Func<IProgress<string>,CancellationToken,Task> start)
    {
        using var cancel=new CancellationTokenSource();
        try { await start(new CancelOnReport(cancel),cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return true; }
        return false;
    }

    internal static async Task Run(Action<string,bool> check)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","inventory",
            Guid.NewGuid().ToString("N")))).FullName;
        string Seed(string relative,byte[] data)
        {
            var path=Path.Combine(root,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            stream.Write(data);
            return path;
        }

        var single=Seed("top.bin",[1,2,3,4,5]);
        var inner=Seed(@"中文 Set\deep\small.dat",[7,8]);
        var other=Seed(@"中文 Set\item.dat",[1,2,3]);
        var zero=Seed("empty.dat",[]);
        var empty=Directory.CreateDirectory(Path.Combine(root,"empty")).FullName;
        var blocked=Seed(@"blocked\payload.bin",[10]);
        File.SetAttributes(Path.GetDirectoryName(blocked)!,FileAttributes.System);
        var folder=Path.GetDirectoryName(other)!;
        var deep=Path.GetDirectoryName(inner)!;
        var scan=await FileInventory.ScanAsync(root,null,default);
        check("L10 recursive inventory includes empty files and skips system branches",scan.Root==root &&
            scan.Bytes==10 && scan.Errors==0 && scan.Skipped==1 &&
            scan.Files.Select(f=>f.Path).Order().SequenceEqual(new[]{single,inner,other,zero}.Order()));
        check("L10 inclusive threshold, descending size and full path search",
            scan.Large(3,"").Select(f=>f.Path).SequenceEqual([single,other]) &&
            scan.Large(2,"sET").Select(f=>f.Path).SequenceEqual([other,inner]) && scan.Large(0,"").Length==4);
        check("L10 literal path search preserves ideographic spaces",scan.Large(0,"sET\u3000").Length==0);
        var top=scan.Children(root);
        var nested=scan.Children(folder);
        check("V10 one level per view with direct files and empty directories",top.Length==4 &&
            top.All(x=>x.Total==10 && x.Status=="complete") &&
            top.Any(x=>x.Path==folder && x.IsDir && x.Size==5) &&
            top.Any(x=>x.Path==empty && x.IsDir && x.Size==0) &&
            top.Any(x=>x.Path==single && !x.IsDir && x.Size==5) && top.Any(x=>x.Path==zero && !x.IsDir) &&
            nested.Length==2 && nested.All(x=>x.Total==5) && nested.Any(x=>x.Path==other && x.Size==3) &&
            nested.Any(x=>x.Path==deep && x.Size==2 && x.IsDir) && scan.Children(deep) is [{Size:2,Total:2}]);

        IEnumerable<FileSystemInfo> Interrupted(DirectoryInfo directory)
        {
            foreach (var item in directory.EnumerateFileSystemInfos()) yield return item;
            if (directory.FullName==deep) throw new IOException();
            if (directory.FullName==empty) throw new UnauthorizedAccessException();
        }
        var partial=await FileInventory.ScanAsync(root,null,default,Interrupted);
        check("L10 V10 interrupted enumeration preserves items and marks affected ancestors only",
            partial.Errors==2 && partial.Bytes==10 && partial.Children(root).Any(x=>x.Path==empty && x.Status=="unavailable") &&
            partial.Children(root).Any(x=>x.Path==folder && x.Status=="partial") &&
            partial.Children(folder).Any(x=>x.Path==deep && x.Status=="partial") &&
            partial.Children(folder).Any(x=>x.Path==other && x.Status=="complete"));
        check("L10 cancellation discards inventory",await Canceled((progress,token)=>FileInventory.ScanAsync(root,progress,token)));

        byte[] data=new byte[131073];
        data[^1]=1;
        var first=Seed(@"copies\1.bin",data);
        var second=Seed(@"copies\2.bin",data);
        var third=Seed(@"copies\3.bin",data);
        var changing=Seed(@"copies\4.bin",data);
        var locked=Seed(@"copies\5.bin",data);
        var linked=Seed(@"copies\6.bin",data);
        data[^1]=2;
        var distinct=Seed(@"copies\7.bin",data);
        var match=Seed(@"copies\8.bin",data);
        var copyRoot=Path.GetDirectoryName(first)!;
        var copies=await FileInventory.ScanAsync(copyRoot,null,default);
        File.SetLastWriteTimeUtc(changing,DateTime.UtcNow.AddDays(-5));
        if (!CreateHardLinkW(Path.Combine(copyRoot,"alias.bin"),linked,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        string[] Snapshot()=>Directory.EnumerateFiles(copyRoot).Order()
            .Select(p=>$"{p}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}")
            .ToArray();
        var before=Snapshot();
        using (File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var result=await DuplicateFinder.FindAsync(copies,data.Length,null,default);
            check("F10 compare complete content and separate equal-length groups",result.Groups.Length==2 &&
                result.Groups.Any(g=>g.Files.Select(f=>f.Path).Order().SequenceEqual(new[]{first,second,third}.Order())) &&
                result.Groups.Any(g=>g.Files.Select(f=>f.Path).Order().SequenceEqual(new[]{distinct,match}.Order())));
            check("F10 reject changed, locked and hard-linked paths without losing valid copies",
                result.Skipped==3 && result.RedundantBytes==393219 && result.Groups.All(g=>g.Size==131073));
            check("F10 threshold excludes undersized files before reading",
                await DuplicateFinder.FindAsync(copies,data.Length+1,null,default) is {Groups.Length:0,Skipped:0});
        }
        check("F10 cancellation discards comparisons",await Canceled((progress,token)=>
            DuplicateFinder.FindAsync(copies,1,progress,token)));
        check("F10 comparison does not change files",Snapshot().SequenceEqual(before));
        check("V10 viewing a previous batch does not rescan",scan.Children(root).Length==4 && scan.Bytes==10);
        await ProtectedInventoryChecks.Run(root,Seed,check);
        PerformanceChecks.Run(check);
    }
}
