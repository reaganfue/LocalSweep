using System.IO;
using System.Runtime.InteropServices;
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

    internal static bool Available(string path)
    {
        const uint read=0x80000000, openReparsePoint=0x00200000;
        using var handle=CreateFileW(path,read,FileShare.None,IntPtr.Zero,FileMode.Open,openReparsePoint,IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandle(handle,out var info) &&
            (info.Attributes & (Scanner.Skip|FileAttributes.Directory|FileAttributes.ReadOnly))==0;
    }

    internal static FileIdentity? Read(string path, Candidate? expected=null, bool directory=false)
    {
        const uint readAttributes=0x80, openReparsePoint=0x00200000, backupSemantics=0x02000000;
        using var handle=CreateFileW(path,readAttributes, FileShare.ReadWrite|FileShare.Delete, IntPtr.Zero,
            FileMode.Open,openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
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

        static long Time(System.Runtime.InteropServices.ComTypes.FILETIME time) =>
            ((long)time.dwHighDateTime<<32) | (uint)time.dwLowDateTime;
    }
}
