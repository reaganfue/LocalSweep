using System.IO;
using LocalSweep;

internal static class ProjectCapacityChecks
{
    internal static void Run(string basePath,Action<string,bool> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(basePath,"project-capacity")).FullName;
        string At(string name)=>Path.Combine(root,name);
        void Seed(string name,int size)
        {
            var path=At(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,new byte[size]);
        }

        File.WriteAllText(At("package.json"),"""{"scripts":{"build":"vite build"}}""");
        Seed("run.log",13);
        Seed("empty.log",0);
        Seed(@"dist\app.js",27);
        Seed(@"dist\chunks\app.css",16);
        Seed(@"dist\chunks\app.js.map",11);
        Seed(@".next\BUILD_ID",8);
        Seed(@".next\draft.pdf",4);
        Seed(@"node_modules\orphan\index.js",18);
        var rows=ProjectRules.Scan(root,default).ToDictionary(item=>item.Path);
        check("PGR1.1 direct log exact bytes",rows.GetValueOrDefault(At("run.log")) is
            {Hold:null,Directory:false,InventoryBytes:13});
        check("PGR1.1 measured empty log is zero",rows.GetValueOrDefault(At("empty.log")) is
            {Hold:null,InventoryBytes:0});
        check("PGR1.1 whole artifact counts every file once",rows.GetValueOrDefault(At("dist")) is
            {Hold:null,Directory:true,InventoryBytes:54});
        foreach(var name in new[]{".next","node_modules"})
            check("PGR1.1 no partial size for retained "+name,rows.GetValueOrDefault(At(name)) is
                {Hold:not null,InventoryBytes:null} held && !held.StillValid());

        var hidden=At(@"dist\chunks");
        if(ProtectedPaths.AddNoRead(hidden)!=null) throw new InvalidOperationException("Invalid fixture path.");
        try
        {
            bool visited=false;
            var visible=ProjectRules.Scan(root,default,syncFolder:path=>
            {
                if(path==At("dist")) visited=true;
                return false;
            }).ToArray();
            check("PGR1.1 skip entire artifact with unreadable descendant before entering it",
                !visited && visible.All(item=>item.Path!=At("dist")) && visible.Any(item=>item.Path==At("run.log")));
            check("PGR1.1 new nested protection invalidates a prior selection",
                rows.GetValueOrDefault(At("dist"))?.StillValid()==false);
        }
        finally { ProtectedPaths.RemoveNoRead(hidden); }

        using var cancellation=new CancellationTokenSource();
        bool cancelled=false;
        try
        {
            ProjectRules.Scan(root,cancellation.Token,syncFolder:path=>
            {
                if(path==At("dist")) cancellation.Cancel();
                return false;
            }).ToArray();
        }
        catch(OperationCanceledException e) when(e.CancellationToken==cancellation.Token) { cancelled=true; }
        check("PGR1.1 cancellation during inspection reaches caller",cancelled);
    }
}
