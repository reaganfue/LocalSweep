using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using IOPath=System.IO.Path;

namespace LocalSweep;

internal sealed record RemovalFolder(string Path,FileIdentity Identity,DateTime Created)
{
    private static readonly Regex Containers=new(
        @"^(Windows.*|Microsoft|Microsoft Games|Common( Files)?|Users|Public|Documents|Downloads|Desktop|Pictures|Videos|Music|Programs|Program Files( \(x86\))?|ProgramData|AppData|Local(Low)?|Roaming|Package Cache|Installer|Temp|InstallShield Installation Information|Uninstall Information|Downloaded Installations|Internet Explorer|Reference Assemblies|winsxs|DirectX(Redist)?|Games|Steam.*|Xbox.*|Clients|Shared|Tools|OneDrive.*|Drivers|AMD|Intel|NVIDIA Corporation)$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    internal static string Normalize(string raw)
    {
        var value=raw.Replace('/','\\').TrimEnd('\\');
        if (value.Length<4 || !char.IsAsciiLetter(value[0]) || value[1..3]!=":\\" ||
            value.AsSpan(3).ContainsAny(":<>\"|?*/%") || !RemovalWindows.SafeText(value) ||
            value[3..].Split('\\').Any(part=>part.Length==0 || part.EndsWith('.') || part.EndsWith(' '))) return "";
        try { return IOPath.GetFullPath(value)==value ? value : ""; }
        catch (ArgumentException) { return ""; }
    }

    // Some vendor keys contain an invalid character in the last component.
    // Keep the whole known branch, even though the leaf cannot be resolved.
    internal static string UncertainParent(string raw)
    {
        var value=raw.Replace('/','\\').TrimEnd('\\');
        int split=value.LastIndexOf('\\');
        if (split<3 || value[(split+1)..] is "." or ".." || value.Contains('~') || value.Contains('%')) return "";
        return Normalize(value[..split]);
    }

    internal static bool Allowed(RemovalItem item,bool forLaunch=false)
    {
        if (item.Type=="Steam" || item.Path.Length==0 || Normalize(item.Path)!=item.Path || item.Registration==null ||
            ProtectedPaths.IsSensitiveTree(item.Path) || Scanner.Within(AppContext.BaseDirectory,item.Path) ||
            item.Path.Contains('~')) return false;
        string leaf=IOPath.GetFileName(item.Path);
        if (Containers.IsMatch(leaf) || !item.Name.Trim().Equals(leaf,StringComparison.OrdinalIgnoreCase) &&
            !(forLaunch && item.Name.StartsWith(leaf+" ",StringComparison.OrdinalIgnoreCase))) return false;
        string Root(Environment.SpecialFolder folder)=>Environment.GetFolderPath(folder);
        string[] roots=item.Registration.Hive switch
        {
            RegistryHive.LocalMachine=>[Root(Environment.SpecialFolder.ProgramFiles),Root(Environment.SpecialFolder.ProgramFilesX86)],
            RegistryHive.CurrentUser when Root(Environment.SpecialFolder.LocalApplicationData) is {Length:>0} local =>
                [IOPath.Combine(local,"Programs")],
            _=>[]
        };
        string parent=IOPath.GetDirectoryName(item.Path)!;
        return roots.Any(root=>root.Length>0 &&
            (root.Equals(parent,StringComparison.OrdinalIgnoreCase) || forLaunch &&
            root.Equals(IOPath.GetDirectoryName(parent),StringComparison.OrdinalIgnoreCase) &&
            IOPath.GetFileName(parent).Equals(item.Publisher,StringComparison.OrdinalIgnoreCase) &&
            !Containers.IsMatch(IOPath.GetFileName(parent))));
    }

    internal static bool Exclusive(RemovalCatalog list,string path,RemovalItem? owner)
    {
        if (list.Errors!=0 || list.AppxError!=null) return false;
        foreach (var other in list.All)
        {
            if (owner!=null && other==owner) continue;
            if (other.UnclearLocation && (other.OwnerParent.Length==0 || Scanner.Within(other.OwnerParent,path) ||
                Scanner.Within(path,other.OwnerParent)) || other.Path.Contains('~') ||
                other.Path.Length>0 && (Scanner.Within(other.Path,path) || Scanner.Within(path,other.Path)) ||
                other.Command.Contains(path+"\\",StringComparison.OrdinalIgnoreCase) ||
                other.Icon.Contains(path+"\\",StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    internal static RemovalFolder? Capture(RemovalCatalog original,RemovalCatalog current,RemovalItem item)
    {
        try
        {
            if (!Allowed(item) || !Exclusive(original,item.Path,item) || !Exclusive(current,item.Path,item) ||
                !FileInventory.AllowedFolder(item.Path) || FileIdentity.Read(item.Path,directory:true) is not { } id)
                return null;
            return new(item.Path,id,Directory.GetCreationTimeUtc(item.Path));
        }
        catch (Exception ex) when (FileInventory.ReadFailure(ex)) { return null; }
    }

    private bool SameDirectory() => FileInventory.AllowedFolder(Path) &&
        FileIdentity.Read(Path,directory:true)==Identity && Directory.GetCreationTimeUtc(Path)==Created;

    internal bool Safe(RemovalCatalog list,CancellationToken token)
    {
        try
        {
            if (!Exclusive(list,Path,null) || !SameDirectory()) return false;
            var guard=new Rule(Path,"解除安裝殘留","");
            var folders=new Stack<DirectoryInfo>();
            folders.Push(new(Path));
            int count=0;
            while (folders.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                if (!FileInventory.AllowedFolder(folder.FullName)) return false;
                foreach (var child in folder.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count>4096 || (child.Attributes & FileInventory.Skip)!=0 ||
                        ProtectedPaths.Contains(child.FullName,guard)) return false;
                    if (child is DirectoryInfo dir)
                    {
                        if (dir.Name.ToLowerInvariant() is not ("cache" or "logs" or "log" or "temp" or "tmp")) return false;
                        folders.Push(dir);
                    }
                    else if (child.Extension.ToLowerInvariant() is not (".log" or ".tmp" or ".cache") ||
                        FileIdentity.Inspect(child.FullName)==null) return false;
                }
            }
            return count>0 && SameDirectory();
        }
        catch (Exception ex) when (FileInventory.ReadFailure(ex)) { return false; }
    }
}
