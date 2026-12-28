using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LocalSweep;

// Identify a format, never establish publisher trust or run any downloaded code.
internal static class InstallerEvidence
{
    private const int MaxXml=1024*1024;
    private const long MaxPackage=2L*1024*1024*1024;

    internal static string? Block(Candidate item)
    {
        string extension=Path.GetExtension(item.Path).ToLowerInvariant();
        if (extension is ".part" or ".partial" or ".crdownload")
            return "下載尚未完成，保留檔案以便續傳。";
        const string uncertain="無法核實安裝檔內容或檔案身分。僅統計空間，請保留並自行確認用途。";
        try
        {
            if (item.Size is <=0 or >MaxPackage || item.Identity==null ||
                !FileInventory.AllowedFolder(Path.GetDirectoryName(item.Path)!) ||
                FileIdentity.Inspect(item.Path) is not { } file || file.Identity!=item.Identity ||
                file.Created!=item.Created || file.Modified!=item.Modified || file.Size!=item.Size) return uncertain;
            using var stream=FileIdentity.OpenIndexed(file);
            bool supported=extension switch
            {
                ".msi"=>Database(item.Path),
                ".exe"=>Executable(stream,item.Path),
                ".appx" or ".msix"=>Package(stream,false),
                ".appxbundle" or ".msixbundle"=>Package(stream,true),
                _=>false
            };
            FileIdentity.VerifyIndexed(stream,file);
            return supported ? null : uncertain;
        }
        catch (Exception e) when (FileInventory.ReadFailure(e) || e is InvalidDataException or BadImageFormatException
            or XmlException or OverflowException or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            return uncertain;
        }
    }

    private static bool Executable(FileStream stream,string path)
    {
        using var image=new PEReader(stream,PEStreamOptions.LeaveOpen);
        var headers=image.PEHeaders;
        if (headers.IsDll || !headers.CoffHeader.Characteristics.HasFlag(Characteristics.ExecutableImage) ||
            headers.PEHeader is not { } pe || pe.AddressOfEntryPoint<=0 ||
            pe.ResourceTableDirectory.Size is <=0 or >16*1024*1024 ||
            !headers.SectionHeaders.Any(section=>section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute)
                && section.VirtualAddress<=pe.AddressOfEntryPoint &&
                (long)pe.AddressOfEntryPoint-section.VirtualAddress<section.SizeOfRawData &&
                (long)section.PointerToRawData+section.SizeOfRawData<=stream.Length)) return false;
        var info=FileVersionInfo.GetVersionInfo(path);
        return new[]{info.FileDescription,info.ProductName,info.OriginalFilename}.Any(text=>
            text!=null && Regex.IsMatch(text,@"(?:^|[\W_])(?:setup|installer)(?:$|[\W_])",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking));
    }

    // Limit the central directory before ZipArchive materializes its entries. Unsupported
    // ZIP64, multi-disk and commented archives stay analysis-only. No payload is extracted.
    private static bool Package(Stream stream,bool bundle)
    {
        if (stream.Length<22) return false;
        Span<byte> end=stackalloc byte[22];
        stream.Position=stream.Length-end.Length;
        stream.ReadExactly(end);
        int count=BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long size=BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        if (!end[..4].SequenceEqual("PK\u0005\u0006"u8) || end[4..8].IndexOfAnyExcept((byte)0)>=0 ||
            count is <3 or >16384 || count!=BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) ||
            size>8*1024*1024 || BinaryPrimitives.ReadUInt32LittleEndian(end[16..])+size!=stream.Position-22 ||
            BinaryPrimitives.ReadUInt16LittleEndian(end[20..])!=0) return false;

        stream.Position=0;
        using var archive=new ZipArchive(stream,ZipArchiveMode.Read,true);
        var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsEncrypted || !entries.TryAdd(entry.FullName,entry) ||
                entry.FullName.Contains('\\') || entry.FullName.StartsWith('/') ||
                entry.FullName.Split('/').Any(part=>part is ".." or ".")) return false;
        }
        bool ManifestBlocks(XElement blocks,XNamespace map,string name)
        {
            if (!entries.TryGetValue(name,out var entry) || entry.Length is <=0 or >MaxXml ||
                entry.CompressedLength>MaxXml ||
                blocks.Elements(map+"File").SingleOrDefault(e=>(string?)e.Attribute("Name")==name.Replace('/','\\')) is not { } record ||
                !long.TryParse((string?)record.Attribute("Size"),out var size) || size!=entry.Length) return false;
            using var data=entry.Open();
            byte[] buffer=new byte[65536];
            foreach (var block in record.Elements(map+"Block"))
            {
                if (size==0) return false;
                int length=(int)Math.Min(buffer.Length,size);
                data.ReadExactly(buffer.AsSpan(0,length));
                var piece=buffer.AsSpan(0,length);
                byte[]? hash=(string?)blocks.Attribute("HashMethod") switch
                {
                    "http://www.w3.org/2001/04/xmlenc#sha256"=>SHA256.HashData(piece),
                    "http://www.w3.org/2001/04/xmldsig-more#sha384"=>SHA384.HashData(piece),
                    "http://www.w3.org/2001/04/xmlenc#sha512"=>SHA512.HashData(piece),
                    _=>null
                };
                if (hash==null || (string?)block.Attribute("Hash")!=Convert.ToBase64String(hash)) return false;
                size-=length;
            }
            return size==0 && data.ReadByte()==-1;
        }
        XElement? Read(string name)
        {
            if (!entries.TryGetValue(name,out var entry) || entry.Length is <=0 or >MaxXml ||
                entry.CompressedLength>MaxXml) return null;
            using var data=entry.Open();
            using var reader=XmlReader.Create(data,new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxXml
            });
            return XDocument.Load(reader).Root;
        }

        const string packageName="AppxManifest.xml",bundleName="AppxMetadata/AppxBundleManifest.xml";
        string manifest=bundle ? bundleName : packageName;
        string type=bundle ? "application/vnd.ms-appx.bundlemanifest+xml" : "application/vnd.ms-appx.manifest+xml";
        XNamespace types="http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace map="http://schemas.microsoft.com/appx/2010/blockmap";
        if (entries.ContainsKey(bundle ? packageName : bundleName) || Read(manifest) is not { } root ||
            Read("[Content_Types].xml") is not { } content || content.Name!=types+"Types" ||
            !content.Elements(types+"Override").Any(e=>(string?)e.Attribute("PartName")=="/"+manifest &&
                (string?)e.Attribute("ContentType")==type) ||
            Read("AppxBlockMap.xml") is not { } blocks || blocks.Name!=map+"BlockMap" ||
            !ManifestBlocks(blocks,map,manifest)) return false;
        XNamespace ns=root.Name.Namespace;
        if (bundle ? root.Name.LocalName!="Bundle" ||
                !Regex.IsMatch(ns.NamespaceName,@"^http://schemas\.microsoft\.com/appx/20[0-9]{2}/bundle$") :
            root.Name.LocalName!="Package" || ns.NamespaceName is not
                ("http://schemas.microsoft.com/appx/manifest/foundation/windows10" or
                 "http://schemas.microsoft.com/appx/2010/manifest" or "http://schemas.microsoft.com/appx/2013/manifest"))
            return false;
        if (root.Elements(ns+"Identity").SingleOrDefault() is not { } identity ||
            string.IsNullOrWhiteSpace((string?)identity.Attribute("Name")) ||
            string.IsNullOrWhiteSpace((string?)identity.Attribute("Publisher")) ||
            !Version.TryParse((string?)identity.Attribute("Version"),out var version) || version.Revision<0) return false;
        if (!bundle) return root.Element(ns+"Properties")!=null;
        var contents=root.Element(ns+"Packages")?.Elements(ns+"Package").ToArray();
        // Inspect one level only, with a single budget for all embedded packages.
        if (contents is not { Length:>0 and <=64 }) return false;
        long budget=32L*1024*1024;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in contents)
        {
            if (package.Attribute("FileName")?.Value is not { } file || !seen.Add(file) ||
                Path.GetExtension(file).ToLowerInvariant() is not (".appx" or ".msix") ||
                !entries.TryGetValue(file,out var embedded) || embedded.Length<=0 ||
                embedded.Length>budget || embedded.CompressedLength>budget) return false;
            budget-=Math.Max(embedded.Length,embedded.CompressedLength);
            byte[] bytes=new byte[(int)embedded.Length];
            using var input=embedded.Open();
            input.ReadExactly(bytes);
            using var nested=new MemoryStream(bytes,false);
            if (input.ReadByte()!=-1 || !Package(nested,false)) return false;
        }
        return true;
    }

    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern uint MsiOpenDatabaseW(string path,nint persist,out uint database);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenViewW(uint database,string sql,out uint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view,uint record);
    [DllImport("msi.dll")] private static extern uint MsiViewFetch(uint view,out uint row);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern uint MsiRecordGetStringW(uint record,uint field,StringBuilder result,ref uint length);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);

    internal static bool Database(string path, Version? update=null)
    {
        // MSIDBOPEN_READONLY. Query the five mandatory installation properties only.
        if (MsiOpenDatabaseW(path,0,out var db)!=0) return false;
        string? Property(string name)
        {
            var query=$"SELECT `Value` FROM `Property` WHERE `Property` = '{name}'";
            if (MsiDatabaseOpenViewW(db,query,out var view)!=0) return null;
            try
            {
                if (MsiViewExecute(view,0)!=0 || MsiViewFetch(view,out var row)!=0) return null;
                try
                {
                    uint length=512;
                    var value=new StringBuilder((int)length);
                    return MsiRecordGetStringW(row,1,value,ref length)==0 ? value.ToString() : null;
                }
                finally { MsiCloseHandle(row); }
            }
            finally { MsiCloseHandle(view); }
        }
        try
        {
            if (update!=null && (Property("Manufacturer")!="LocalSweep" || Property("ProductName")!="LocalSweep" ||
                Property("UpgradeCode")!="{4B8F7ABC-02B2-428B-BC2C-267528845E81}" ||
                Property("ProductVersion")!=update.ToString(3) ||
                string.Equals(Property("ProductCode"),UpgradeClient.Product,StringComparison.OrdinalIgnoreCase)))
                return false;
            return Guid.TryParseExact(Property("ProductCode"),"B",out var code) && code!=Guid.Empty &&
                Version.TryParse(Property("ProductVersion"),out _) && ushort.TryParse(Property("ProductLanguage"),out _) &&
                !string.IsNullOrWhiteSpace(Property("ProductName")) && !string.IsNullOrWhiteSpace(Property("Manufacturer"));
        }
        finally { MsiCloseHandle(db); }
    }
}
