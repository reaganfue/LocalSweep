using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LocalSweep;

// Read identity from the handle itself. A replacement may have identical dates and length.
public readonly record struct FileIdentity(uint Volume, ulong Index)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Modified;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint length,uint flags);

    // Opening metadata must not follow a newly substituted link or recall remote content.
    private const uint OpenReparsePoint=0x00200000,OpenNoRecall=0x00100000;

    internal static IndexedFile? Inspect(string path)
    {
        if(ProtectedPaths.NoRead(path) || (File.GetAttributes(path)&FileInventory.Skip)!=0) return null;
        const uint readAttributes=0x80;
        using var handle=CreateFileW(@"\\?\"+path,readAttributes,FileShare.ReadWrite|FileShare.Delete,
            IntPtr.Zero,FileMode.Open,OpenReparsePoint|OpenNoRecall,IntPtr.Zero);
        return Describe(handle,path);
    }

    private static IndexedFile? Describe(SafeFileHandle handle,string path,bool directory=false)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle,out var info))
            throw new IOException("無法取得檔案資訊。");
        if ((info.Attributes & FileInventory.Skip)!=0 || info.Attributes.HasFlag(FileAttributes.Directory)!=directory ||
            (!directory && info.Links!=1)) return null;
        var identity=new FileIdentity(info.Volume,((ulong)info.IndexHigh<<32)|info.IndexLow);
        if (identity.Index==0) return null;
        var expected=@"\\?\"+path;
        var resolved=new StringBuilder(expected.Length+1);
        if (GetFinalPathNameByHandleW(handle,resolved,(uint)resolved.Capacity,0)!=expected.Length ||
            !expected.Equals(resolved.ToString(),StringComparison.OrdinalIgnoreCase))
            throw new IOException("檔案位置已變更或無法確認。");
        return new(path,directory ? 0 : ((long)info.SizeHigh<<32)|info.SizeLow,DateTime.FromFileTimeUtc(Time(info.Modified)))
        {
            Created=DateTime.FromFileTimeUtc(Time(info.Created)),Identity=identity,Attributes=info.Attributes
        };
    }

    private static SafeFileHandle OpenDirectory(string path,FileShare share) =>
        CreateFileW(@"\\?\"+path,0x80,share,IntPtr.Zero,FileMode.Open,
            0x02000000|OpenReparsePoint|OpenNoRecall,IntPtr.Zero);

    internal static IndexedFile? InspectDirectory(string path)
    {
        using var handle=OpenDirectory(path,FileShare.ReadWrite|FileShare.Delete);
        return Describe(handle,path,true);
    }

    internal static SafeFileHandle LockDirectory(IndexedFile folder)
    {
        var handle=OpenDirectory(folder.Path,FileShare.ReadWrite);
        try
        {
            VerifyDirectory(handle,folder);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static void VerifyDirectory(SafeFileHandle handle,IndexedFile folder)
    {
        if(!FileInventory.AllowedFolder(folder.Path) || ProtectedPaths.InventoryOnly(folder.Path) ||
            Describe(handle,folder.Path,true)!=folder || InspectDirectory(folder.Path)!=folder)
            throw new IOException("資料夾已變更或無法核對。");
    }

    internal static FileStream OpenIndexed(IndexedFile file)
    {
        const uint read=0x80000000,sequentialScan=0x08000000;
        if (ProtectedPaths.InventoryOnly(file.Path) || !FileInventory.AllowedFolder(Path.GetDirectoryName(file.Path)!) ||
            Inspect(file.Path)!=file)
            throw new IOException("檔案自掃描後已變更。");
        var handle=CreateFileW(@"\\?\"+file.Path,read,FileShare.Read,IntPtr.Zero,FileMode.Open,
            OpenReparsePoint|OpenNoRecall|sequentialScan,IntPtr.Zero);
        try
        {
            if (Describe(handle,file.Path)!=file) throw new IOException("無法確認讀取中的檔案。");
            return new FileStream(handle,FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static void VerifyIndexed(FileStream stream,IndexedFile file)
    {
        if (Describe(stream.SafeFileHandle,file.Path)!=file ||
            !FileInventory.AllowedFolder(Path.GetDirectoryName(file.Path)!) || Inspect(file.Path)!=file)
            throw new IOException("檔案在比對期間已變更。");
    }

    private static long Time(System.Runtime.InteropServices.ComTypes.FILETIME time) =>
        ((long)time.dwHighDateTime<<32) | (uint)time.dwLowDateTime;

    internal static bool Available(string path)
    {
        if(ProtectedPaths.NoRead(path) || ProtectedPaths.InventoryOnly(path) ||
            (File.GetAttributes(path)&FileInventory.Skip)!=0 ||
            ProtectedPaths.SyncFolder(Path.GetDirectoryName(path)!)) return false;
        const uint read=0x80000000;
        using var handle=CreateFileW(path,read,FileShare.None,IntPtr.Zero,FileMode.Open,OpenReparsePoint|OpenNoRecall,IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandle(handle,out var info) &&
            (info.Attributes & (Scanner.Skip|FileAttributes.Directory|FileAttributes.ReadOnly))==0;
    }

    internal static FileIdentity? Read(string path, Candidate? expected=null, bool directory=false)
    {
        if(ProtectedPaths.NoRead(path)) return null;
        const uint readAttributes=0x80, openReparsePoint=0x00200000, backupSemantics=0x02000000;
        using var handle=CreateFileW(path,readAttributes, FileShare.ReadWrite|FileShare.Delete, IntPtr.Zero,
            FileMode.Open,openReparsePoint | OpenNoRecall | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle,out var info) ||
            info.Attributes.HasFlag(FileAttributes.Directory)!=directory ||
            (info.Attributes & Scanner.Skip)!=0 || (!directory && info.Links!=1)) return null;
        var id=new FileIdentity(info.Volume,((ulong)info.IndexHigh<<32)|info.IndexLow);
        if (id.Index==0) return null;
        if (expected!=null && (id!=expected.Identity ||
            (((long)info.SizeHigh<<32)|info.SizeLow)!=expected.Size ||
            Time(info.Created)!=expected.Created.ToFileTimeUtc() ||
            Time(info.Modified)!=expected.Modified.ToFileTimeUtc())) return null;
        return id;
    }
}
