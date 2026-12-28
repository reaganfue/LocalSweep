using System.IO;
using System.Runtime.InteropServices;
using static LocalSweep.ShellInterop;

namespace LocalSweep;

internal sealed class WindowsRecycleBin : IRecycleBin
{
    // Never assume yes to a Windows prompt. Never process related files or recurse into a folder.
    private const uint Silent=0x4, RenameOnCollision=0x8, NoErrorUI=0x400, NoRecursion=0x1000,
        NoConnectedElements=0x2000, WarnOnDestruction=0x4000, RecycleOnDelete=0x80000, EarlyFailure=0x100000;
    internal static uint Flags(bool restore) => Silent|NoErrorUI|EarlyFailure|NoRecursion|NoConnectedElements|
        (restore ? RenameOnCollision : RecycleOnDelete|WarnOnDestruction);

    public long? FreeSpace(string root)=>new DriveInfo(root[..3]).AvailableFreeSpace;

    private static bool Absent(string path)
    {
        try { _=File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
    }

    private static bool RecycledFile(string path,Candidate expected)
    {
        if (!path.StartsWith(expected.Path[..3]+@"$Recycle.Bin\",StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(path).StartsWith("$R",StringComparison.OrdinalIgnoreCase)) return false;
        for (DirectoryInfo? dir=Directory.GetParent(path);dir!=null;dir=dir.Parent)
            if ((File.GetAttributes(dir.FullName)&FileAttributes.ReparsePoint)!=0) return false;
        return FileIdentity.Read(path,expected)!=null;
    }

    internal static bool Allowed(Candidate file,RecycleReceipt? restore=null)
    {
        if (restore!=null && (!ReferenceEquals(restore.Original,file) || restore.Consumed)) return false;
        // Project markers or the Downloads location may change after recycling. Only the
        // exact deep-scan item returned by the Shell can use its original recovery location.
        bool originalDeep=restore!=null && file.Rule.DeepRoots!=null && file.Rule.Access==RuleAccess.Confirm
            && file.Rule.Id.StartsWith("deep.",StringComparison.Ordinal);
        string path=file.Path;
        return file.Identity!=null && path.Length>3 && char.IsAsciiLetter(path[0]) && path[1]==':' && path[2]=='\\'
            && !path.AsSpan(3).Contains(':') && Path.GetFullPath(path)==path
            && !path.Split('\\').Any(s=>s.EndsWith(' ') || s.EndsWith('.'))
            && new DriveInfo(path[..3]).DriveType==DriveType.Fixed
            && file.CanSelect && (originalDeep || MatchesCatalog(file,RuleRoots.Current));
    }

    internal static bool MatchesCatalog(Candidate file, RuleRoots roots)
    {
        if (file.Rule.Id.StartsWith("deep.",StringComparison.Ordinal))
            return file.Rule.DeepRoots!=null && file.Rule.Access==RuleAccess.Confirm && DeepRules.Matches(file,roots);
        var targets=RuleCatalog.ForScope(file.Path,roots,default,out int errors);
        return errors==0 && Scanner.Match(new FileInfo(file.Path),targets) is { } rule &&
            rule.Access is RuleAccess.Recycle or RuleAccess.Confirm && ScanComparison.SameRule(file.Rule,rule);
    }

    internal static bool CheckPath(WorkItem item,string parent,FileIdentity parentId)
    {
        var file=item.File;
        if (!Scanner.AllowedAncestors(parent,file.Rule) ||
            FileIdentity.Read(parent,directory:true)!=parentId) return false;
        if (item.Restore is { } receipt)
            return RestoreDestinationAvailable(file.Path,receipt,parentId) && RecycledFile(receipt.BinPath,file);
        return file.CanSelect && (file.Rule.Access!=RuleAccess.Confirm || item.Confirmed) &&
            (file.Rule.DeepRoots==null || MatchesCatalog(file,RuleRoots.Current)) &&
            Scanner.Old(file.Created,file.Modified,DateTime.UtcNow,file.Rule.MinDays) &&
            FileIdentity.Read(file.Path,file)!=null && new UsageGuard().Check(file.Rule,file.Path)==null;
    }

    internal static bool RestoreDestinationAvailable(string path,RecycleReceipt receipt,FileIdentity parentId) =>
        !receipt.Consumed && parentId==receipt.Parent && Absent(path);

    public BinResult Apply(WorkItem item,CancellationToken stop)
    {
        var file=item.File;
        bool restoring=item.Restore!=null;
        IFileOperation? op=null;
        IShellItem? source=null, folder=null;
        bool submitted=false;
        string? actual=null;
        BinResult Unknown() => BinResult.Uncertain("無法完整核實 Windows 回執。請檢查原路徑及資源回收筒。"+
            (string.IsNullOrEmpty(actual) ? "" : " Windows 回報位置　"+actual));
        try
        {
            if (!Allowed(file,item.Restore) || Path.GetDirectoryName(file.Path) is not { } parent ||
                FileIdentity.Read(parent,directory:true) is not { } parentId)
                return new(Outcome.Skipped,"限本機固定磁碟、內建規則及可確認身分的檔案。");
            if (!CheckPath(item,parent,parentId))
                return new(Outcome.Skipped,restoring ?
                    "原位置已被占用、上層目錄改變，或無法確認回收項目。未覆寫檔案。" :
                    "檔案已變更、唯讀、程式正在使用或無法確認狀態。請關閉相關程式後重新掃描。");
            var sink=new RecycleSink(item,parent,parentId,stop);
            op=Operation();
            op.SetOperationFlags(Flags(restoring));
            if (item.Restore is { } ticket)
            {
                folder=Parse(parent);
                source=FromId(ticket.ItemId);
                if (PathOf(source)!=ticket.BinPath || PathOf(folder)!=parent)
                    return new(Outcome.Skipped,"回收項目或復原位置不符。");
                op.MoveItem(source,folder,Path.GetFileName(file.Path),sink);
            }
            else
            {
                source=Parse(file.Path);
                if (PathOf(source)!=file.Path) return new(Outcome.Skipped,"Windows 解析的檔案路徑已變更。");
                op.DeleteItem(source,sink);
            }
            if (stop.IsCancellationRequested) return new(Outcome.NotStarted,"已取消。");
            submitted=true;
            int hr=op.PerformOperations();
            actual=sink.Output;
            op.GetAnyOperationsAborted(out var aborted);
            if (sink.Refused && !sink.Accepted && actual==null)
                return stop.IsCancellationRequested ? new(Outcome.NotStarted,"已取消。") :
                    new(Outcome.Skipped,"Windows 未確認回收方式，或最後核對發現變更。");
            if (!sink.Accepted || hr!=0 || aborted || sink.Result!=0 || string.IsNullOrEmpty(actual))
            {
                if (actual==null && (aborted || hr<0 || sink.Result<0) && CheckPath(item,parent,parentId))
                    return new(Outcome.Failed,$"Windows 未完成操作（0x{(sink.Result??hr):X8}），原項目仍在。");
                return Unknown();
            }
            if (item.Restore is { } original)
                return actual==file.Path && FileIdentity.Read(actual,file)!=null &&
                    FileIdentity.Read(parent,directory:true)==parentId && Absent(original.BinPath)
                    ? new(Outcome.Restored,"已核對原路徑、檔案身分、大小及時間。") : Unknown();
            if (sink.ItemId==null || !Absent(file.Path) || !RecycledFile(actual,file)) return Unknown();
            return new(Outcome.Recycled,"已確認 Windows 回收項目。",new(sink.ItemId,actual,parentId) {Original=file});
        }
        catch (Exception ex)
        {
            return submitted ? Unknown() : new(Outcome.Failed,$"無法準備 Windows 作業（0x{ex.HResult:X8}），請檢查權限或檔案狀態。");
        }
        finally
        {
            if (op!=null) Marshal.ReleaseComObject(op);
            if (source!=null) Marshal.ReleaseComObject(source);
            if (folder!=null) Marshal.ReleaseComObject(folder);
        }
    }
}

[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
internal sealed class RecycleSink(WorkItem request,string parent,FileIdentity parentId,CancellationToken token) : ISink
{
    private const int Abort=unchecked((int)0x80004004);
    private const uint RecycleIfPossible=0x80, OverwriteExisting=0x02;
    internal bool Accepted { get; private set; }
    internal bool Refused { get; private set; }
    internal int? Result { get; private set; }
    internal string? Output { get; private set; }
    internal byte[]? ItemId { get; private set; }

    private int Before(Func<bool> matches)
    {
        try
        {
            if (!Accepted && !Refused && !token.IsCancellationRequested && matches() &&
                WindowsRecycleBin.CheckPath(request,parent,parentId))
            {
                Accepted=true;
                return 0;
            }
        }
        catch (Exception) { /* No managed exception may escape a Shell callback. */ }
        Refused=true;
        return Abort;
    }

    public int PreDeleteItem(uint flags,IShellItem item) => Before(()=>request.Restore==null &&
        (flags&RecycleIfPossible)!=0 && PathOf(item)==request.File.Path);
    public int PreMoveItem(uint flags,IShellItem item,IShellItem folder,nint name) => Before(()=>
        request.Restore is { } receipt && (flags&OverwriteExisting)==0 &&
        PathOf(item)==receipt.BinPath && PathOf(folder)==parent &&
        Marshal.PtrToStringUni(name)==Path.GetFileName(request.File.Path));

    private int After(int hr,IShellItem? output,bool restore)
    {
        try
        {
            if (Result!=null || restore!=(request.Restore!=null)) { Result=Abort; return Abort; }
            Result=hr;
            if (output!=null)
            {
                Output=PathOf(output);
                if (!restore) ItemId=SaveId(output);
            }
            return 0;
        }
        catch (Exception) { Result=Abort; return Abort; }
    }

    public int PostDeleteItem(uint flags,IShellItem item,int hr,IShellItem? output)=>After(hr,output,false);
    public int PostMoveItem(uint flags,IShellItem item,IShellItem folder,nint name,int hr,IShellItem? output)=>After(hr,output,true);
    public int StartOperations()=>0;
    public int FinishOperations(int hr)=>0;
    public int UpdateProgress(uint total,uint done)=>0;
    public int ResetTimer()=>0;
    public int PauseTimer()=>0;
    public int ResumeTimer()=>0;
    public int PreRenameItem(uint f,nint i,nint n)=>Abort;
    public int PostRenameItem(uint f,nint i,nint n,int hr,nint o)=>Abort;
    public int PreCopyItem(uint f,nint i,nint d,nint n)=>Abort;
    public int PostCopyItem(uint f,nint i,nint d,nint n,int hr,nint o)=>Abort;
    public int PreNewItem(uint f,nint d,nint n)=>Abort;
    public int PostNewItem(uint f,nint d,nint n,nint t,uint a,int hr,nint o)=>Abort;
}
