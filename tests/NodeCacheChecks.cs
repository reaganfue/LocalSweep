using System.Diagnostics;
using System.IO;
using LocalSweep;

internal static class NodeCacheChecks
{
    internal static async Task Run(string directory,Action<string,bool> check)
    {
        foreach(var id in new[]{"npm","pnpm"})
        {
            string local=Path.Combine(directory,id);
            string root=Path.Combine(local,id=="npm" ? @"npm-cache\_cacache" : @"pnpm\store\v10");
            string payload=Path.Combine(root,id=="npm" ? @"content-v2\sha512\aa\bb\"+new string('c',124) :
                @"files\aa\"+new string('c',126)+"-exec");
            Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
            File.WriteAllText(payload,"test");
            string catalog=Path.Combine(root,id=="npm" ? @"index-v5\af\03\"+new string('2',60) :
                @"index\af\"+new string('2',62)+"-demo@1.0.0.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalog)!);
            File.WriteAllText(catalog,"{}");
            Directory.CreateDirectory(Path.Combine(root,"tmp"));
            var excluded=new Exclusions();
            string answer=id=="npm" ? Path.GetDirectoryName(root)! : root;
            int changes=0;
            string? redirect=null;
            bool fail=false, idle=true, wrongCache=false;
            var tool=new OwnerCacheNode.Tool(@"C:\Program Files\nodejs\node.exe","cli.js","sample");
            Task<string> Run(ProcessStartInfo info,bool change,CancellationToken token)
            {
                string[] commands=id=="npm" ? ["cache","clean","--force"] : ["store","prune"];
                check("clean.node isolated "+id,info.FileName==tool.Node && info.ArgumentList[0]==tool.Script &&
                    !info.UseShellExecute && !info.Environment.ContainsKey("NODE_OPTIONS") &&
                    info.ArgumentList.Any(a=>a.EndsWith("="+(id=="npm" ? answer : Path.GetDirectoryName(root))) ) &&
                    (!change || commands.All(info.ArgumentList.Contains)));
                if(!change && info.ArgumentList.Contains("cache-dir")) return Task.FromResult(wrongCache ? local : root);
                if(!change) return Task.FromResult(redirect ?? answer);
                changes++;
                if(fail) throw new IOException();
                return Task.FromResult("");
            }
            var host=new OwnerCacheNode.Host(local,()=>false,_=>idle,_=>tool,Run);
            Task<OwnerCacheNode.Plan> Prepare()=>OwnerCacheNode.PrepareAsync(id,excluded,default,host);
            async Task<bool> Rejected()
            {
                try { await Prepare(); return false; }
                catch (Exception e) when (e is InvalidDataException or IOException) { return true; }
            }
            var plan=await Prepare();
            check("clean.node inventory "+id,plan.Root==root && plan.Bytes==6 && changes==0);
            redirect=local;
            check("clean.node redirect "+id,await Rejected() && (await OwnerCacheNode.ClearAsync(plan,excluded,default,host)).State=="Blocked");
            redirect=null;
            if(id=="pnpm")
            {
                wrongCache=true;
                check("clean.node secondary cache scope",await Rejected());
                wrongCache=false;
            }
            idle=false;
            check("clean.node busy "+id,await Rejected());
            idle=true;
            foreach(var path in new[]{local,root,Path.Combine(root,"absent")})
            {
                excluded.Add(path);
                check("clean.node exclusion "+id,await Rejected());
                excluded.Remove(path);
            }
            using(var locked=File.Open(payload,FileMode.Open,FileAccess.Read,FileShare.None))
                check("clean.node locked "+id,await Rejected());
            check("clean.node changed tool "+id,(await OwnerCacheNode.ClearAsync(plan,excluded,default,
                host with {Resolve=_=>tool with {Digest="changed"}})).State=="Blocked");
            check("clean.node admin "+id,(await OwnerCacheNode.ClearAsync(plan,excluded,default,
                host with {Elevated=()=>true})).State=="Blocked" && changes==0);
            check("clean.node unchanged after tool exit "+id,(await OwnerCacheNode.ClearAsync(plan,excluded,default,host)).State==
                (id=="npm" ? "Unknown" : "Completed") && changes==1);
            fail=true;
            check("clean.node interrupted "+id,(await OwnerCacheNode.ClearAsync(await Prepare(),excluded,default,host)).State=="Unknown" && changes==2);
            var stale=await Prepare();
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(payload)!,"data"),"new");
            check("clean.node changed tree "+id,(await OwnerCacheNode.ClearAsync(stale,excluded,default,host)).State=="Blocked" && changes==2);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(payload)!,".npmrc"),"synthetic");
            check("clean.node sensitive "+id,await Rejected());
            foreach(bool emptyRoot in id=="npm" ? new[]{false,true} : Array.Empty<bool>())
            {
                // Only rename this test's fresh fixture. Keep all bytes for inspection.
                string sandbox=Path.GetFullPath(Path.Combine(directory,Guid.NewGuid().ToString("N")));
                string parent=Path.Combine(sandbox,"npm-cache");
                string cache=Path.Combine(parent,"_cacache");
                string kept=Path.Combine(parent,"retained-sample");
                string sample=Path.Combine(cache,@"index-v5\aa\bb",new string('c',60));
                if(Path.Exists(sandbox) || !Scanner.Within(sandbox,Path.GetFullPath(Path.Combine("artifacts","node"))) ||
                    Path.GetDirectoryName(cache)!=parent || Path.GetDirectoryName(kept)!=parent)
                    throw new InvalidOperationException();
                Directory.CreateDirectory(Path.GetDirectoryName(sample)!);
                using(var stream=new FileStream(sample,FileMode.CreateNew,FileAccess.Write)) stream.WriteByte(42);
                int called=0;
                var isolated=host with {Local=sandbox,Run=(info,change,token)=>
                {
                    if(!change) return Task.FromResult(parent);
                    token.ThrowIfCancellationRequested();
                    if(++called!=1 || Scanner.LocalDirectory(cache)!=cache || Path.Exists(kept) ||
                        !Directory.EnumerateFiles(cache,"*",SearchOption.AllDirectories).SequenceEqual([sample]))
                        throw new InvalidOperationException();
                    Directory.Move(cache,kept);
                    if(emptyRoot) Directory.CreateDirectory(cache);
                    return Task.FromResult("");
                }};
                var selected=await OwnerCacheNode.PrepareAsync(id,excluded,default,isolated);
                var result=await OwnerCacheNode.ClearAsync(selected,excluded,default,isolated);
                bool observed=emptyRoot ? Directory.Exists(cache) && !Directory.EnumerateFileSystemEntries(cache).Any()
                    && result.Detail.Contains(Units.Format(0)) : !Path.Exists(cache);
                check("clean.node npm successful receipt "+(emptyRoot ? "empty root" : "verified absence"),called==1 &&
                    result is {State:"Completed",Evidence:"npm:0"} && observed &&
                    File.ReadAllBytes(Path.Combine(kept,Path.GetRelativePath(cache,sample))).SequenceEqual(new byte[]{42}));
            }
            int index=0;
            foreach(string relative in new[]{"notes.txt",@"tmp\holiday.jpg",id=="npm" ? @"content-v2\notes.txt" : @"files\aa\notes.txt",
                id=="npm" ? @"index-v5\aa\bb\notes.txt" : @"index\aa\unrelated.json",
                id=="npm" ? @"content-v2\sha512\aa\bb\abcd" : @"files\aa\abcd"})
            {
                string other=Path.Combine(local,"other"+index++);
                string target=Path.Combine(other,Path.GetRelativePath(local,root));
                var foreign=Path.Combine(target,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
                File.WriteAllText(foreign,"test");
                bool foreignDenied=false;
                int queries=0;
                try { await OwnerCacheNode.PrepareAsync(id,excluded,default,host with { Local=other,
                    Run=(_,_,_)=>{ queries++;return Task.FromResult(id=="npm" ? Path.GetDirectoryName(target)! : target); } }); }
                catch(InvalidDataException) { foreignDenied=true; }
                check("clean.node unrelated file "+id+" "+relative,foreignDenied && queries==0);
            }
        }
    }
}
