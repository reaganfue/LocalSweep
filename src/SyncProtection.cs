using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LocalSweep;

internal static partial class ProtectedPaths
{
    private static readonly string[] ModelStores =
        [@"\.ollama\models\",@"\Ollama\models\",@"\.cache\huggingface\hub\",@"\.lmstudio\models\"];
    private static readonly string[] CloudNames =
        ["OneDrive","Dropbox","Google Drive","GoogleDrive","Google 雲端硬碟","Google 云端硬盘"];
    private static readonly string[] RegisteredRoots=OneDriveRoots();
    private static volatile Exclusions manual=new();
    internal static string[] NoReadRoots=>manual.Entries;

    // Only the UI thread edits these session-only rules. Background scans read immutable snapshots.
    internal static string? AddNoRead(string path)
    {
        var copy=manual.Copy();
        if(copy.Add(path) is string error) return error;
        manual=copy;
        return null;
    }

    internal static void RemoveNoRead(string path)
    {
        var copy=manual.Copy();
        if(copy.Remove(path)) manual=copy;
    }

    private static string[] OneDriveRoots()
    {
        var paths=new Exclusions();
        foreach(var name in new[]{"OneDrive","OneDriveConsumer","OneDriveCommercial"})
            if(Environment.GetEnvironmentVariable(name) is {Length:>0} path) paths.Add(path);
        try
        {
            using var accounts=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            if(accounts!=null)
                foreach(string account in accounts.GetSubKeyNames())
                {
                    using var key=accounts.OpenSubKey(account);
                    if(key?.GetValue("UserFolder") is string path) paths.Add(path);
                }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Registered sync roots, path names, and offline/recall attributes are checked independently.
        }
        return paths.Entries;
    }

    private static bool CloudName(ReadOnlySpan<char> name)
    {
        foreach(var prefix in CloudNames)
            if(name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
                (name.Length==prefix.Length || name[prefix.Length..].StartsWith(" - ") ||
                name[prefix.Length..].StartsWith(" ("))) return true;
        return false;
    }

    internal static bool NoRead(string path)
    {
        if(manual.Matches(path)) return true;
        foreach(var root in RegisteredRoots) if(Scanner.Within(path,root)) return true;
        foreach(var range in path.AsSpan().Split('\\'))
            if(CloudName(path.AsSpan()[range])) return true;
        return false;
    }

    // CF_SYNC_ROOT_INFO_BASIC contains just the 64-bit sync root file ID.
    [DllImport("cldapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int CfGetSyncRootInfoByPath(string path,int infoClass,out long id,uint length,out uint returned);

    internal static bool SyncFolder(string path)
    {
        if(NoRead(path)) return true;
        if(path.Length==3 && CloudName(new DriveInfo(path).VolumeLabel)) return true;
        return CfGetSyncRootInfoByPath(path,0,out _,sizeof(long),out _)==0;
    }

    internal static bool VirtualDisk(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".vmdk" or ".vdi" or ".qcow" or ".qcow2";

    internal static bool InventoryOnly(string path) => VirtualDisk(path) || ModelAsset(path);

    internal static bool ModelAsset(string path)
    {
        if(Path.GetExtension(path).ToLowerInvariant() is
            ".gguf" or ".safetensors" or ".onnx" or ".ckpt" or ".ggml" or ".pth" or ".pt") return true;
        var bounded=path+"\\";
        foreach(var store in ModelStores) if(bounded.Contains(store,StringComparison.OrdinalIgnoreCase)) return true;
        return Environment.GetEnvironmentVariable("OLLAMA_MODELS") is {Length:>0} custom &&
            Scanner.Within(path,Path.TrimEndingDirectorySeparator(custom.Replace('/','\\')));
    }
}
