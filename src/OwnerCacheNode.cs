using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace LocalSweep;

internal static class OwnerCacheNode
{
    internal sealed record Tool(string Node,string Script,string Digest);
    internal sealed record Host(string Local,Func<bool> Elevated,Func<string,bool> Idle,Func<string,Tool> Resolve,
        Func<ProcessStartInfo,bool,CancellationToken,Task<string>> Run);
    internal sealed record Plan(string Id,string Root,ScopeProof Proof,Tool Tool)
    {
        internal long Bytes=>Proof.File.Size;
    }

    private static Host Windows()=>new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ScopeProof.Elevated,ProjectRules.NodeIdle,Resolve,RunAsync);

    internal static Task<Plan> PrepareAsync(string id,Exclusions exclusions,CancellationToken token)=>
        PrepareAsync(id,exclusions,token,Windows());

    internal static Task<MaintenanceResult> ClearAsync(Plan plan,Exclusions exclusions,CancellationToken token)=>
        ClearAsync(plan,exclusions,token,Windows());

    private static InvalidDataException Refuse()=>new("無法核對安裝來源、快取位置或使用狀態，已保留快取。");

    private static string Root(string id,string local)
    {
        if(!Path.IsPathFullyQualified(local) || local[1]!=':' || new DriveInfo(local[..3]).DriveType!=DriveType.Fixed)
            throw Refuse();
        return Path.Combine(local,id switch
        {
            "npm"=>@"npm-cache\_cacache",
            "pnpm"=>@"pnpm\store\v10",
            _=>throw Refuse()
        });
    }

    private static void Guard(string root,Exclusions excluded,Host host,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(host.Elevated()) throw new InvalidDataException("套件工具限一般使用者權限。");
        if(excluded.Matches(root) || excluded.Entries.Any(x=>Scanner.Within(x,root)))
            throw new InvalidDataException("快取與排除清單重疊，已保留。");
        if(ProtectedPaths.IsSensitiveTree(root) || Scanner.LocalDirectory(root)!=root) throw Refuse();
        if(!host.Idle(root)) throw new InvalidDataException("套件工具仍在執行或無法核對程序，請先關閉使用快取的程式。");
    }

    // The owner command can remove the entire store, including unrelated files.
    // Recognize both directory levels and leaf names. Even tmp must be empty.
    private static bool CacheEntry(string root,string relative,bool folder)
    {
        static bool Hex(string value,int length)=>value.Length==length && value.All(char.IsAsciiHexDigitLower);
        if(relative==root || relative=="tmp") return folder;
        var parts=relative.Split(Path.DirectorySeparatorChar);
        bool npm=Path.GetFileName(root)=="_cacache";
        if(npm)
        {
            // cacache splits the digest into two pairs of hex digits and the remainder.
            bool content=parts[0]=="content-v2";
            if(!content && parts[0]!="index-v5") return false;
            if(parts.Length==1) return folder;
            int length=!content ? 64 : parts[1] switch
            {
                "sha1"=>40, "sha256"=>64, "sha384"=>96, "sha512"=>128, _=>0
            };
            if(length==0) return false;
            int start=content ? 2 : 1;
            for(int i=start;i<start+2;i++)
            {
                if(parts.Length==i) return folder;
                if(!Hex(parts[i],2)) return false;
            }
            return folder ? parts.Length==start+2 :
                parts.Length==start+3 && Hex(parts[^1],length-4);
        }
        if(parts[0] is not ("files" or "index")) return false;
        if(parts.Length==1) return folder;
        if(!Hex(parts[1],2)) return false;
        if(folder) return parts.Length==2;
        if(parts.Length!=3) return false;
        string name=parts[2];
        if(parts[0]=="files")
            return Hex(name.EndsWith("-exec",StringComparison.Ordinal) ? name[..^5] : name,126);
        // pnpm 10 uses index/ab/<62 hex digits>-<package identifier>.json.
        return name.Length>68 && Hex(name[..62],62) && name[62]=='-' &&
            name.EndsWith(".json",StringComparison.Ordinal) && name[63..^5].Contains('@');
    }

    private static ScopeProof Inventory(string root,Exclusions exclusions,CancellationToken token)
    {
        var proof=ScopeProof.Capture(new(root,"套件快取","工具管理",true,()=>true,ReviewKind.Storage),exclusions,token);
        foreach(string relative in proof.Contents)
        {
            token.ThrowIfCancellationRequested();
            string path=relative==root ? root : Path.Combine(root,relative);
            bool folder=(File.GetAttributes(path)&FileAttributes.Directory)!=0;
            if(!CacheEntry(root,relative,folder)) throw new InvalidDataException("快取含有無法辨識的項目或暫存資料，已保留。");
            if(!ProjectRules.Free(path,folder) || (!folder && ExtendedRules.Personal(new FileInfo(path))) ||
                Path.GetFileName(path).ToLowerInvariant() is ".npmrc" or ".pnpmfile.cjs" or "pnpm-workspace.yaml")
                throw Refuse();
        }
        return proof;
    }

    private static async Task Locate(string id,string root,Tool tool,Host host,CancellationToken token)
    {
        async Task Verify(string expected,bool cache=false)
        {
            var response=await host.Run(Command(id,root,tool,false,cache),false,token).ConfigureAwait(false);
            if(!response.TrimEnd('\r','\n').Replace('/','\\').Equals(expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工具回報的快取路徑不符，已保留。");
        }
        await Verify(id=="npm" ? Path.GetDirectoryName(root)! : root).ConfigureAwait(false);
        if(id=="pnpm") await Verify(root,true).ConfigureAwait(false);
    }

    internal static async Task<Plan> PrepareAsync(string id,Exclusions exclusions,CancellationToken token,Host host)
    {
        string root=Root(id,host.Local);
        if(!Directory.Exists(root)) throw new InvalidDataException("找不到可讀的標準快取目錄。");
        Guard(root,exclusions,host,token);
        var tool=host.Resolve(id);
        var proof=Inventory(root,exclusions,token);
        if(proof.File.Size==0) throw new InvalidDataException("沒有可核對的套件快取。");
        await Locate(id,root,tool,host,token).ConfigureAwait(false);
        return new(id,root,proof,tool);
    }

    internal static async Task<MaintenanceResult> ClearAsync(Plan plan,Exclusions exclusions,CancellationToken token,Host host)
    {
        string id=plan.Id;
        bool sent=false;
        try
        {
            string root=Root(id,host.Local);
            Guard(root,exclusions,host,token);
            if(root!=plan.Root || plan.Tool!=host.Resolve(id)) throw Refuse();
            await Locate(id,root,plan.Tool,host,token).ConfigureAwait(false);
            string parent=Path.GetDirectoryName(root)!;
            if(FileIdentity.Read(parent,directory:true) is not {} parentId || !plan.Proof.Current(parentId,token))
                throw Refuse();
            Guard(root,exclusions,host,token);
            if(plan.Tool!=host.Resolve(id)) throw Refuse();
            var command=Command(id,root,plan.Tool,true);
            token.ThrowIfCancellationRequested();
            sent=true;
            await host.Run(command,true,token).ConfigureAwait(false);
            long? left;
            if(FileIdentity.Read(parent,directory:true)!=parentId || Scanner.LocalDirectory(parent)!=parent)
                throw Refuse();
            if(id=="npm" && !Directory.EnumerateFileSystemEntries(parent).Any(p=>p.Equals(root,StringComparison.OrdinalIgnoreCase)))
            {
                // npm removes _cacache itself. An unreadable path cannot prove absence.
                left=null;
            }
            else
            {
                var after=Inventory(root,exclusions,token);
                if(id=="npm" && after.Contents.Skip(1).Any()) throw Refuse();
                left=after.File.Size;
            }
            string observed=left is long bytes ? $"執行後盤點 {Units.Format(bytes)}。" : "原快取目錄已不存在，無法重新盤點容量。";
            return new(id,"Completed",0,$"{id} 已完成。執行前盤點 {Units.Format(plan.Bytes)}。{observed}",id+":0");
        }
        catch(Exception ex)
        {
            if(sent) return new(id,"Unknown",null,"無法完整核對工具結果，可能已移除部分快取。請檢查原工具，勿重送。");
            return ex is OperationCanceledException && token.IsCancellationRequested
                ? new(id,"Cancelled",null,"已取消，沒有清除快取。")
                : new(id,"Blocked",null,"工具、路徑或快取狀態無法核對，未送出清除。");
        }
    }

    private static Tool Resolve(string id)
    {
        string programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if(!Path.IsPathFullyQualified(programs) || Scanner.LocalDirectory(programs)!=programs) throw Refuse();
        string install=Path.Combine(programs,"nodejs");
        string node=Path.Combine(install,"node.exe");
        string script=Path.Combine(install,"node_modules",id,id=="npm" ? @"bin\npm-cli.js" : @"bin\pnpm.cjs");
        if(!File.Exists(node) || !File.Exists(script))
            throw new InvalidDataException("僅支援 Program Files 下的 Node.js 和同目錄安裝的 npm 或 pnpm 10 工具。");
        string package=Path.Combine(install,"node_modules",id,"package.json");
        using var user=WindowsIdentity.GetCurrent();
        var principal=new WindowsPrincipal(user);
        var system=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
        var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
        var installer=new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        foreach(string path in new[]{node,script,package})
        {
            if(!FileInventory.AllowedFolder(Path.GetDirectoryName(path)!)) throw Refuse();
            for(FileSystemInfo? item=new FileInfo(path); item!=null && item.FullName!=programs;
                item=item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            {
                var acl=item is FileInfo entry ? (FileSystemSecurity)entry.GetAccessControl() : ((DirectoryInfo)item).GetAccessControl();
                if(acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                    (owner!=system && owner!=admins && owner!=installer))
                    throw Refuse();
                const FileSystemRights write=FileSystemRights.WriteData|FileSystemRights.AppendData|FileSystemRights.Delete|
                    FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
                foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                    if(rule.AccessControlType==AccessControlType.Allow && (rule.PropagationFlags&PropagationFlags.InheritOnly)==0 &&
                        (rule.FileSystemRights&write)!=0 && rule.IdentityReference is SecurityIdentifier sid &&
                        (sid==user.User || principal.IsInRole(sid))) throw Refuse();
            }
        }
        string Digest(string path)
        {
            var file=FileIdentity.Inspect(path) ?? throw Refuse();
            using var input=FileIdentity.OpenIndexed(file);
            string digest=Convert.ToHexString(SHA256.HashData(input));
            FileIdentity.VerifyIndexed(input,file);
            return digest;
        }
        if(RemovalExecutable.Signer(node) is not ("OpenJS Foundation" or "Node.js Foundation"))
            throw new InvalidDataException("無法驗證 Node.js 發行者簽章，已保留快取。");
        var manifest=FileIdentity.Inspect(package) ?? throw Refuse();
        if(manifest.Size is <=0 or >1048576) throw Refuse();
        using var stream=FileIdentity.OpenIndexed(manifest);
        using var doc=JsonDocument.Parse(stream);
        FileIdentity.VerifyIndexed(stream,manifest);
        var name=doc.RootElement.GetProperty("name").GetString();
        var version=doc.RootElement.GetProperty("version").GetString();
        if(name!=id || !Version.TryParse(version,out var parsed) ||
            (id=="pnpm" ? parsed.Major!=10 : parsed.Major is <9 or >11))
            throw new InvalidDataException("僅支援 npm 9–11 或 pnpm 10 的標準安裝。");
        string versionDigest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version!)));
        return new(node,script,Digest(node)+Digest(script)+versionDigest);
    }

    private static ProcessStartInfo Command(string id,string root,Tool tool,bool change,bool cache=false)
    {
        string install=Path.GetDirectoryName(tool.Node)!;
        string parent=Path.GetDirectoryName(root)!;
        var start=new ProcessStartInfo(tool.Node)
        {
            WorkingDirectory=install,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
            StandardOutputEncoding=Encoding.UTF8
        };
        var env=start.Environment;
        env.Clear();
        env["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["PATH"]=install;
        env["USERPROFILE"]=install;
        env["HOME"]=install;
        env["APPDATA"]=install;
        env["LOCALAPPDATA"]=install;
        env["CI"]="true";
        env["NPM_CONFIG_USERCONFIG"]=Path.Combine(install,"isolated-user.npmrc");
        env["NPM_CONFIG_GLOBALCONFIG"]=Path.Combine(install,"isolated-global.npmrc");
        env["NPM_CONFIG_IGNORE_SCRIPTS"]="true";
        env["NPM_CONFIG_UPDATE_NOTIFIER"]="false";
        env["NPM_CONFIG_OFFLINE"]="true";
        start.ArgumentList.Add(tool.Script);
        string[] args=id=="npm" ? change ? ["cache","clean","--force"] : ["config","get","cache"] :
            change ? ["store","prune"] : cache ? ["config","get","cache-dir"] : ["store","path"];
        foreach(var arg in args) start.ArgumentList.Add(arg);
        if(id=="npm")
        {
            start.ArgumentList.Add("--cache="+parent);
            start.ArgumentList.Add("--logs-max=0");
            start.ArgumentList.Add("--logs-dir="+root);
        }
        else
        {
            start.ArgumentList.Add("--store-dir="+parent);
            // pnpm also checks cacheDir/dlx. Confine it to the reviewed tree.
            env["NPM_CONFIG_CACHE_DIR"]=root;
            start.ArgumentList.Add("--config.cache-dir="+root);
            start.ArgumentList.Add("--config.ignore-pnpmfile=true");
            start.ArgumentList.Add("--config.manage-package-manager-versions=false");
            start.ArgumentList.Add("--config.use-store-server=false");
        }
        return start;
    }

    private static async Task<string> RunAsync(ProcessStartInfo info,bool change,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(change ? 180 : 15));
        using var process=new Process{StartInfo=info};
        timeout.Token.ThrowIfCancellationRequested();
        if(!process.Start()) throw Refuse();
        try
        {
            process.StandardInput.Close();
            var stdout=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,timeout.Token);
            await Task.WhenAll(stdout,stderr,process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if(process.ExitCode!=0) throw Refuse();
            return await stdout.ConfigureAwait(false);
        }
        catch
        {
            if(!process.HasExited) process.Kill(entireProcessTree:true);
            throw;
        }
    }
}
