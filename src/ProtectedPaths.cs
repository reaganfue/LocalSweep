using System.IO;

namespace LocalSweep;

internal static partial class ProtectedPaths
{
    private static readonly HashSet<string> Trees=new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",".svn",".hg",".ssh",".gnupg",".aws",".azure",".kube",".password-store",
        "$Recycle.Bin","System Volume Information","WindowsApps",".codex",".claude",".docker",
        "Local Extension Settings","Sync Extension Settings","Managed Extension Settings",
        "Extension State","Extension Rules","Extension Scripts","Sync Data"
    };

    private static readonly string[] ProtectedSegments=
    [
        @"\Microsoft\Credentials\",@"\Microsoft\Protect\",@"\Microsoft\Crypto\",@"\Microsoft\Vault\",
        @"\Microsoft\SystemCertificates\",@"\Microsoft\Windows\Start Menu\",@"\Adobe\Common\Team Projects Cache\",
        @"\pypoetry\Cache\virtualenvs\",@"\.yarn\cache\",@"\.yarn\berry\cache\",@"\Yarn\Berry\cache\",@"\User\History\"
    ];

    private static readonly HashSet<string> Names=new(StringComparer.OrdinalIgnoreCase)
    {
        "Login Data", "Login Data For Account", "Cookies", "History", "Bookmarks", "Bookmarks.bak",
        "Web Data", "Local State", "Preferences", "Secure Preferences", "Extensions", "Local Storage",
        "IndexedDB", "Service Worker", "Session Storage", "Sessions", "workspaceStorage", "globalStorage",
        "logins.json", "key4.db", "places.sqlite", "cookies.sqlite", "prefs.js", "formhistory.sqlite",
        ".env", ".npmrc", ".netrc", "credentials", "credentials.json", "secrets.json",
        "id_rsa", "id_ed25519", "id_ecdsa", "wallet.dat"
    };

    internal static bool IsSensitiveTree(string path) =>
        SensitiveLocation(path) || path.Split('\\').Any(Trees.Contains);

    private static bool SensitiveLocation(string path)
    {
        if(NoRead(path) || InventoryOnly(path) || Scanner.Within(path,AppContext.BaseDirectory)) return true;
        string bounded=path+"\\";
        return ProtectedSegments.Any(part=>bounded.Contains(part,StringComparison.OrdinalIgnoreCase));
    }

    // Only the WindowsApps parent of this exact Store package is exempt. Check
    // session rules and protected segments against the actual, unmodified path.
    internal static Func<string,bool>? PackageInventoryBlocker(RemovalItem package)
    {
        if(!RemovalPackages.Valid(package) || RemovalFolder.Normalize(package.Path)!=package.Path ||
            Scanner.Within(AppContext.BaseDirectory,package.Path)) return null;
        string parent=Path.GetDirectoryName(package.Path)!;
        if(IsSensitiveTree(Path.GetDirectoryName(parent)!)) return null;
        var rule=new Rule(parent,"","");
        return path=>!Scanner.Within(path,package.Path) || RemovalFolder.Normalize(path)!=path ||
            SensitiveLocation(path) || path[(parent.Length+1)..].Split('\\').Any(Trees.Contains) ||
            SensitiveEntry(path,rule);
    }

    internal static bool Contains(string path,Rule rule) => IsSensitiveTree(path) || SensitiveEntry(path,rule);

    private static bool SensitiveEntry(string path,Rule rule)
    {
        if (path.AsSpan(3).Contains(':')) return true;
        if (Path.GetExtension(path).ToLowerInvariant() is ".pfx" or ".p12" or ".pem" or ".key" or ".kdbx") return true;
        // Only compare profile data names relative to the matched cache. A parent project
        // may itself have a perfectly ordinary name such as "History".
        foreach (var part in Path.GetRelativePath(rule.Root,path).Split('\\'))
            if (Names.Contains(part) || Names.Contains(part.Split('-')[0]) ||
                part.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
