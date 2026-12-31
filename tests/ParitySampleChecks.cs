using System.IO;
using System.Text.Json;
using LocalSweep;

internal static class ParitySampleChecks
{
    internal static void Run(Action<string,bool> check,Func<string,string> full,Func<string,string,int,string> seed)
    {
        void Add(string path,string data="{}")=>seed(@"parity\"+path,data,120);
        var game=full(@"parity\game");
        string[] trees=["Assets","Temp","Packages"];
        foreach(var tree in trees)
        {
            Add($@"game\{tree}\nested\package.json");
            Add($@"game\{tree}\nested\build.log");
        }
        Add(@"game\other\package.json");
        Add(@"game\other\build.log");
        Add(@"game\Assets\Scene.unity");
        var before=ProjectRules.Scan(game,default).ToArray();
        check("purge.unity one marker still allows ordinary projects",before.Length==4 && before.All(p=>p.StillValid()));
        Add(@"game\ProjectSettings\ProjectVersion.txt","invalid");
        check("purge.unity new ancestor marker invalidates prior candidates",
            before.Count(p=>p.StillValid())==1 && before.Single(p=>p.StillValid()).Path==Path.Combine(game,@"other\build.log"));
        check("purge.unity skip protected trees and retain sibling",
            ProjectRules.Scan(game,default).Select(p=>p.Path).SequenceEqual([Path.Combine(game,@"other\build.log")]));
        foreach(var tree in trees)
            check("purge.unity direct nested root "+tree,!ProjectRules.Scan(Path.Combine(game,tree,"nested"),default,true).Any());
        Add(@"ambiguous\Assets\nested\package.json");
        Add(@"ambiguous\Assets\nested\build.log");
        Add(@"ambiguous\ProjectSettings","invalid");
        check("purge.unity ambiguous settings marker blocked",
            !ProjectRules.Scan(full(@"parity\ambiguous\Assets\nested"),default,true).Any());

        StatusSnapshot Sample(long? available,params StatusProcess[] extra)
        {
            var cpu=Enumerable.Range(1,5).Select(i=>new StatusProcess(i,"cpu",i,1024));
            return new(default,"fixture",0,null,[],100,available,[],null,null,new(null,null,null,null,null),
                [],99,[..cpu,..extra],[]);
        }
        var idle=new StatusProcess(6,"idle",0,2048);
        var unknown=new StatusProcess(7,"editor",null,4096);
        var snapshot=Sample(11,idle,unknown);
        check("status.memory CPU top five independent of memory",snapshot.Processes.Select(p=>p.Id).SequenceEqual([5,4,3,2,1]) &&
            snapshot.TopMemoryProcess==unknown && Sample(11,idle).TopMemoryProcess==idle);
        check("status.memory threshold and missing data",Sample(12,idle).MemoryDiagnosis==null &&
            Sample(null,idle).MemoryDiagnosis==null && Sample(101,idle).MemoryDiagnosis==null &&
            Sample(11,new StatusProcess(0,"system",null,8192)).TopMemoryProcess is {Id:>0,WorkingSetBytes:1024});
        var empty=new StatusSnapshot(default,"fixture",0,null,[],100,0,[],null,null,new(null,null,null,null,null),[],9,[],[]);
        check("status.memory empty sample",empty.TopMemoryProcess==null && empty.MemoryDiagnosis==null);
        var json=JsonSerializer.SerializeToElement(snapshot);
        check("status.memory exports independent working set leader",json.TryGetProperty("TopMemoryProcess",out var leader) &&
            leader.GetProperty("WorkingSetBytes").GetInt64()==4096 && json.GetProperty("MemoryDiagnosis").GetString()?.Contains("editor（PID 7）")==true);
    }
}
