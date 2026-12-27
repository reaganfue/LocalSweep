using System.Runtime.InteropServices;

namespace LocalSweep;

// IUnknown slot order follows Windows SDK ShObjIdl_core.h. Unused slots stay private to this adapter.
internal static class ShellInterop
{
    private static readonly Guid ItemId=typeof(IShellItem).GUID;
    private static readonly Guid OperationId=new("3AD05575-8857-4850-9277-11B85BDB8E09");

    [DllImport("shell32.dll", ExactSpelling=true, CharSet=CharSet.Unicode, PreserveSig=false)]
    private static extern void SHCreateItemFromParsingName(string path,nint context,in Guid iid,out IShellItem item);
    [DllImport("shell32.dll", ExactSpelling=true, PreserveSig=false)]
    private static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item,out nint list);
    [DllImport("shell32.dll", ExactSpelling=true, PreserveSig=false)]
    private static extern void SHCreateItemFromIDList([In] byte[] list,in Guid iid,out IShellItem item);
    [DllImport("shell32.dll", ExactSpelling=true)]
    private static extern int ILGetSize(nint list);

    internal static IFileOperation Operation() =>
        (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(OperationId,true)!)!;

    internal static IShellItem Parse(string path)
    {
        SHCreateItemFromParsingName(path,0,ItemId,out var item);
        return item;
    }

    internal static IShellItem FromId(byte[] id)
    {
        SHCreateItemFromIDList(id,ItemId,out var item);
        return item;
    }

    internal static byte[] SaveId(IShellItem item)
    {
        SHGetIDListFromObject(item,out var pidl);
        try
        {
            int size=ILGetSize(pidl);
            if (size<=2) throw new InvalidOperationException("無法取得回收項目識別碼。");
            var copy=new byte[size];
            Marshal.Copy(pidl,copy,0,size);
            return copy;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    internal static string PathOf(IShellItem item)
    {
        const uint fileSystemPath=0x80058000;
        item.GetDisplayName(fileSystemPath,out var value);
        try { return Marshal.PtrToStringUni(value) ?? ""; }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(nint context,in Guid handler,in Guid iid,out nint value);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form,out nint name);
        void GetAttributes(uint mask,out uint attributes);
        void Compare(IShellItem other,uint hint,out int order);
    }

    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        void Advise(ISink sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(IShellItem item,nint name,nint sink);
        void RenameItems(nint items,nint name);
        void MoveItem(IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)] string name,ISink sink);
        void MoveItems(nint items,IShellItem folder);
        void CopyItem(IShellItem item,IShellItem folder,nint name,nint sink);
        void CopyItems(nint items,IShellItem folder);
        void DeleteItem(IShellItem item,ISink sink);
        void DeleteItems(nint items);
        void NewItem(IShellItem folder,uint attributes,nint name,nint template,nint sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags,nint item,nint name);
        [PreserveSig] int PostRenameItem(uint flags,nint item,nint name,int result,nint output);
        [PreserveSig] int PreMoveItem(uint flags,IShellItem item,IShellItem folder,nint name);
        [PreserveSig] int PostMoveItem(uint flags,IShellItem item,IShellItem folder,nint name,int result,IShellItem? output);
        [PreserveSig] int PreCopyItem(uint flags,nint item,nint folder,nint name);
        [PreserveSig] int PostCopyItem(uint flags,nint item,nint folder,nint name,int result,nint output);
        [PreserveSig] int PreDeleteItem(uint flags,IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags,IShellItem item,int result,IShellItem? output);
        [PreserveSig] int PreNewItem(uint flags,nint folder,nint name);
        [PreserveSig] int PostNewItem(uint flags,nint folder,nint name,nint template,uint attributes,int result,nint output);
        [PreserveSig] int UpdateProgress(uint total,uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
