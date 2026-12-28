using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using LocalSweep;

internal static class InstallerChecks
{
    // A private, inert MSI database. Create only a Property table, never install a product.
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern uint MsiOpenDatabaseW(string path,nint mode,out uint database);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenViewW(uint database,string query,out uint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view,uint record);
    [DllImport("msi.dll")] private static extern uint MsiDatabaseCommit(uint database);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);

    private static void Database(string path,bool complete)
    {
        static void Check(uint status)
        {
            if (status!=0) throw new InvalidDataException($"MSI fixture {status}");
        }
        Check(MsiOpenDatabaseW(path,3,out var db)); // MSIDBOPEN_CREATE
        void Execute(string sql)
        {
            Check(MsiDatabaseOpenViewW(db,sql,out var view));
            try { Check(MsiViewExecute(view,0)); }
            finally { MsiCloseHandle(view); }
        }
        try
        {
            Execute("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(255) NOT NULL PRIMARY KEY `Property`)");
            void Add(string name,string value)=>Execute($"INSERT INTO `Property` (`Property`, `Value`) VALUES ('{name}', '{value}')");
            Add("ProductName","Example"); Add("ProductVersion","1.2.3");
            Add("ProductLanguage","1033"); Add("Manufacturer","Example");
            if (complete) Add("ProductCode","{D6AE7630-E60A-46E5-9041-BBAA580A8484}");
            Check(MsiDatabaseCommit(db));
        }
        finally { MsiCloseHandle(db); }
    }

    private static byte[] Executable(bool installer)
    {
        // The built apphost is only fixture data. Give its version resource a Setup description.
        var bytes=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Checks.exe"));
        if (installer)
        {
            byte[] from=Encoding.Unicode.GetBytes("Checks"),to=Encoding.Unicode.GetBytes("Setup ");
            for(int offset=0;bytes.AsSpan(offset).IndexOf(from) is int i && i>=0;offset+=from.Length)
            {
                offset+=i;
                to.CopyTo(bytes,offset);
            }
        }
        return bytes;
    }

    internal static byte[] Package(bool bundle=false,string? invalid=null,bool wrongType=false,bool wrongMap=false,
        bool badHash=false,byte[]? embedded=null)
    {
        using var stream=new MemoryStream();
        using (var archive=new ZipArchive(stream,ZipArchiveMode.Create,true))
        {
            void Write(string name,byte[] data)
            {
                using var part=archive.CreateEntry(name,CompressionLevel.NoCompression).Open();
                part.Write(data);
            }
            const string identity="<Identity Name=\"Sample.Product\" Publisher=\"CN=Example\" Version=\"1.0.0.0\"/>";
            string manifest=bundle ? "AppxMetadata/AppxBundleManifest.xml" : "AppxManifest.xml";
            string xml=bundle ? "<Bundle xmlns=\"http://schemas.microsoft.com/appx/2013/bundle\" SchemaVersion=\"1.0\">"+
                identity+"<Packages><Package Type=\"application\" FileName=\"Sample.appx\" Version=\"1.0.0.0\"/></Packages></Bundle>" :
                "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\">"+identity+
                "<Properties><DisplayName>Example</DisplayName><PublisherDisplayName>Publisher</PublisherDisplayName>"+
                "<Logo>logo.png</Logo></Properties></Package>";
            var data=Encoding.UTF8.GetBytes(invalid??xml);
            Write(manifest,data);
            if (bundle) Write("Sample.appx",embedded??Package());
            var hash=badHash ? "!" : Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(data));
            var mapped=wrongMap ? "wrong.xml" : manifest.Replace('/','\\');
            Write("AppxBlockMap.xml",Encoding.UTF8.GetBytes(
                "<BlockMap xmlns=\"http://schemas.microsoft.com/appx/2010/blockmap\" HashMethod=\"http://www.w3.org/2001/04/xmlenc#sha256\">"+
                $"<File Name=\"{mapped}\" Size=\"{data.Length}\" LfhSize=\"{30+manifest.Length}\"><Block Hash=\"{hash}\"/></File></BlockMap>"));
            var type=bundle!=wrongType ? "bundlemanifest" : "manifest";
            Write("[Content_Types].xml",Encoding.UTF8.GetBytes(
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"+
                $"<Override PartName=\"/{manifest}\" ContentType=\"application/vnd.ms-appx.{type}+xml\"/>"+
                "<Override PartName=\"/AppxBlockMap.xml\" ContentType=\"application/vnd.ms-appx.blockmap+xml\"/></Types>"));
        }
        return stream.ToArray();
    }

    private static string Seed(string folder,string name,byte[]? data=null)
    {
        var path=Path.Combine(folder,name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (data==null) Database(path,name=="old.msi");
        else File.WriteAllBytes(path,data);
        var stamp=DateTime.UtcNow.AddDays(-120);
        File.SetCreationTimeUtc(path,stamp);
        File.SetLastWriteTimeUtc(path,stamp);
        return path;
    }

    internal static string[] Create(string folder) =>
        [Seed(folder,"ToolSetup.exe",Executable(true)),Seed(folder,"old.msi"),Seed(folder,"pkg.msix",Package()),
         Seed(folder,"app.appx",Package()),Seed(folder,"bundle.msixbundle",Package(true))];

    internal static async Task Run(Action<string,bool> check)
    {
        string folder=Path.GetFullPath(Path.Combine("artifacts","installer",Guid.NewGuid().ToString("N")));
        string Full(string name)=>Path.Combine(folder,name);
        var roots=new RuleRoots(Full("Local"),Full("Roaming"),folder,Full("Windows"),Full("ProgramData"));
        var scanner=new Scanner(engine:Full("absent.exe")) { Locations=roots };
        var downloads=Full("Downloads");
        var valid=Create(downloads).Append(Seed(downloads,"app.appxbundle",Package(true))).ToArray();
        string[] broken=[
            Seed(downloads,"text.msi",[1,2,3,4,5]),Seed(downloads,"empty.msi",[]),
            Seed(downloads,"ole.msi",[0xd0,0xcf,0x11,0xe0,0xa1,0xb1,0x1a,0xe1]),Seed(downloads,"missing.msi"),
            Seed(downloads,"setup.exe","MZ"u8.ToArray()),Seed(downloads,"other-installer.exe",Executable(false)),
            Seed(downloads,"foo.msix","PK"u8.ToArray()),Seed(downloads,"wrong.appxbundle",Package()),
            Seed(downloads,"wrong.msix",Package(true)),Seed(downloads,"empty.appx",Package(invalid:"<Package/>")),
            Seed(downloads,"oversize.appx",Package(invalid:new string('x',1100000))),
            Seed(downloads,"dtd.msix",Package(invalid:"<!DOCTYPE Package><Package/>")),
            Seed(downloads,"bad-hash.msix",Package(badHash:true)),
            Seed(downloads,"tiny.msixbundle",Package(true,embedded:[0])),
            Seed(downloads,"bad-inner.appxbundle",Package(true,embedded:Package(badHash:true))),
            Seed(downloads,"claim.msix",Package(wrongType:true)),Seed(downloads,"map.msixbundle",Package(true,wrongMap:true)),
            Seed(downloads,"missing.msi.crdownload",[1,2,3]),Seed(downloads,"setup.exe.part",Executable(true)),
            Seed(downloads,"pending.appx.partial",Package())];
        string[] sensitive=[
            Seed(folder,@"Local\Temp\.ssh\old.log",[1]),Seed(folder,@"Local\Temp\.git\old.tmp",[1]),
            Seed(folder,@"Local\D3DSCache\credentials.json",[1]),Seed(folder,@"Local\D3DSCache\key.pfx",[1]),
            Seed(folder,@"Local\D3DSCache\Cookies-wal",[1])];
        var ordinary=Seed(folder,@"Local\Temp\old.tmp",[2]);
        var originals=broken.ToDictionary(p=>p,File.ReadAllBytes);
        var preview=(await scanner.ScanAsync(folder,default,true)).Preview!;
        var items=preview.Items;
        check("S11 six valid content types retain confirmation",valid.All(p=>items.Any(i=>i.Path==p && i.CanSelect &&
            i.Rule.Access==RuleAccess.Confirm && i.Rule.MinDays==30 && WindowsRecycleBin.MatchesCatalog(i,roots))));
        foreach (var p in broken)
            check("S11 analyze only "+Path.GetFileName(p),items.Any(i=>i.Path==p && !i.CanSelect &&
                i.Rule.Access==RuleAccess.AnalyzeOnly && i.Rule.Impact==Impact.Blocked && !WindowsRecycleBin.MatchesCatalog(i,roots)));
        check("S11 sensitive paths cannot enter cleanup alongside real Temp",items.Any(i=>i.Path==ordinary && i.CanSelect) &&
            items.All(i=>!sensitive.Contains(i.Path) || !i.CanSelect));
        check("S11 invalid files unchanged",originals.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)));

        var target=items.Single(i=>i.Path==valid[2]);
        var model=new ReviewModel();
        model.Reset(preview);
        model.SetAll(model.Rows.Where(r=>r.File.Path==target.Path),true);
        var dry=await model.PrepareDryRun(folder).RunAsync(null,default);
        model.TryPublish(dry,folder,default);
        var request=CleanupExecution.Prepare(model,folder,model.LastSimulation,1);
        File.WriteAllBytes(target.Path,new byte[target.Size]);
        File.SetLastWriteTimeUtc(target.Path,target.Modified);
        check("S11 changed content despite identical attributes",FileIdentity.Read(target.Path,target)!=null &&
            !WindowsRecycleBin.MatchesCatalog(target,roots) && Revalidator.Inspect(target,folder,DateTime.UtcNow)!=FileState.Matched);
        var bin=new TestBin();
        request?.ConfirmExtra();
        var report=request==null ? null : await request.RunAsync(bin,null,default);
        check("S11 late corruption blocks dispatch",report?.Count(Outcome.Skipped)==1 && bin.Calls.Count==0);
    }
}
