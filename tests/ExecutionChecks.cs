using LocalSweep;
using System.IO;
using System.Runtime.InteropServices;

internal static class ExecutionChecks
{
    private sealed class Track : IProgress<int>
    {
        internal readonly List<int> Seen=[];
        public void Report(int value)=>Seen.Add(value);
    }
    internal static async Task Run(Preview sample,string root,Action<string,bool> check)
    {
        var rules=Scanner.StandardRules().Single(r=>r.Category=="使用者暫存") with {Root=root};
        var files=sample.Items.Select(f=>f with {Rule=rules}).ToArray();
        NativeReadOnly(files[0],Path.GetDirectoryName(files[0].Path)!,check);
        var model=new ReviewModel();
        model.Reset(new(files,0));
        model.SetAll(model.Rows,true);
        CleanupExecution? Prepare(int n=2)=>CleanupExecution.Prepare(model,root,model.LastSimulation,n);
        check("F6 unverified batch refused",Prepare()==null);
        var dry=await model.PrepareDryRun(root).RunAsync(null,default);
        check("F6 match verified and no standard or conservative items",model.TryPublish(dry,root,default)
            && Prepare(1)==null && Prepare(0)==null && Prepare()!.Items.Count==2);
        check("F6 different scope refused",CleanupExecution.Prepare(model,root+"2",model.LastSimulation,2)==null);
        var fake=new TestBin();
        var progress=new Track();
        var first=Prepare()!;
        var success=await first.RunAsync(fake,progress,default);
        check("F6 receipt, zero delta and exact progress",success.Amount==400 && success.Difference==0 &&
            success.Rows.All(r=>r.CanRestore) && progress.Seen.SequenceEqual([1,2]));
        try { await first.RunAsync(fake,null,default); check("F6 no replay",false); }
        catch (InvalidOperationException) {check("F6 no replay",fake.Calls.Count==2);}
        var retry=CleanupExecution.Restore(success)!;
        fake.Handler=_=>new(Outcome.Skipped,"衝突");
        var conflicts=await retry.RunAsync(fake,null,default);
        check("F6 refused restore keeps receipts",conflicts.Amount==0 && success.Rows.All(r=>r.CanRestore));
        fake.Handler=null;
        var one=await CleanupExecution.Restore(success,success.Rows[1])!.RunAsync(fake,null,default);
        check("F6 single restore exact path and outstanding count",one.Amount==100 && fake.Calls.Last().File.Path==files[1].Path &&
            CleanupExecution.Restore(success)!.Items.Count==1 && CleanupExecution.Restore(success,success.Rows[1])==null);
        fake.Handler=_=>throw new IOException();
        var unknown=await CleanupExecution.Restore(success)!.RunAsync(fake,null,default);
        check("F6 uncertain restore cannot repeat",unknown.Uncertain && CleanupExecution.Restore(success)==null);
        fake.Calls.Clear();
        fake.Handler=_=>new(Outcome.Recycled,"缺回執");
        var lost=await Prepare()!.RunAsync(fake,null,default);
        check("F6 missing receipt stops remaining",lost.Uncertain && lost.Amount==0 &&
            lost.Rows[1].Result.State==Outcome.NotStarted && fake.Calls.Count==1);
        fake.Calls.Clear();
        using var cancel=new CancellationTokenSource();
        fake.Handler=_=> {cancel.Cancel();return new(Outcome.Recycled,"成功",new([],"bin",new(2,2)));};
        var partial=await Prepare()!.RunAsync(fake,null,cancel.Token);
        check("F6 in-flight success retained after cancel",partial.Canceled && partial.Amount==300 &&
            partial.Rows[0].CanRestore && partial.Count(Outcome.NotStarted)==1 && fake.Calls.Count==1);
        var stopped=await Prepare()!.RunAsync(fake,null,cancel.Token);
        check("F6 canceled before first item",stopped.Count(Outcome.NotStarted)==2 && fake.Calls.Count==1);
        fake.Calls.Clear();
        fake.Handler=item=>item.File.Size==300 ? new(Outcome.Failed,"無法回收") :
            new(Outcome.Recycled,"成功",new([],"bin",new(1,1)));
        var mixed=await Prepare()!.RunAsync(fake,null,default);
        check("F6 confirmed failure can continue",mixed.Amount==100 && mixed.Count(Outcome.Failed)==1 && !mixed.Uncertain);
        var wrong=files[0] with {Identity=files[1].Identity};
        check("F6 mismatched file ID same metadata",Revalidator.Inspect(wrong,root,DateTime.UtcNow)==FileState.Changed);
        var plan=model.LastSimulation;
        var stale=Prepare()!;
        fake.Calls.Clear();
        model.Exclude(files[0].Path);
        check("F6 old confirmation invalid after exclusion",CleanupExecution.Prepare(model,root,plan,2)==null);
        var changedPlan=await stale.RunAsync(fake,null,default);
        check("F6 excluded after preparing list makes whole request stale",fake.Calls.Count==0 &&
            changedPlan.Count(Outcome.NotStarted)==2);
    }

    // No Shell work is queued or performed. Only read a fixture ID, register and detach a callback.
    private static void NativeReadOnly(Candidate file,string root,Action<string,bool> check)
    {
        Exception? failure=null;
        var thread=new Thread(()=>
        {
            try
            {
                uint flags=WindowsRecycleBin.Flags(false);
                check("F6 shell recycle warning, no automatic consent, no connected items",
                    (flags&0x86000)==0x86000 && (flags&0x10)==0 && (WindowsRecycleBin.Flags(true)&8)!=0);
                check("F6 native refuses nonstandard fixture roots",!WindowsRecycleBin.Allowed(file));
                var folder=FileIdentity.Read(root,directory:true)!.Value;
                var collision=new WorkItem(file,new([1],"missing",folder));
                check("F6 restore refuses an occupied original name",!WindowsRecycleBin.CheckPath(collision,root,folder));
                var available=Path.Combine(root,"unoccupied.tmp");
                check("F6 same parent and receipt permit unoccupied name only",
                    WindowsRecycleBin.RestoreDestinationAvailable(available,collision.Restore!,folder) &&
                    !WindowsRecycleBin.RestoreDestinationAvailable(file.Path,collision.Restore!,folder));
                check("F6 restore refuses replaced parent even with no name collision",
                    !WindowsRecycleBin.RestoreDestinationAvailable(available,collision.Restore!,new(folder.Volume,folder.Index+1)));
                var sink=new RecycleSink(new(file),root,folder,default);
                var source=ShellInterop.Parse(file.Path);
                var copy=ShellInterop.FromId(ShellInterop.SaveId(source));
                var op=ShellInterop.Operation();
                try
                {
                    check("F6 Shell item ID round trip without writes",ShellInterop.PathOf(copy)==file.Path);
                    op.SetOperationFlags(flags);
                    op.Advise(sink,out uint cookie);
                    op.Unadvise(cookie);
                    check("F6 native callback veto without recycle flag",sink.PreDeleteItem(0,source)<0 && sink.Refused);
                    var valid=new RecycleSink(new(file),root,folder,default);
                    check("F6 native callback positive control no operations queued",valid.PreDeleteItem(0x80,source)==0);
                    check("F6 no repeat callback",valid.PreDeleteItem(0x80,source)<0);
                    var fileResult=new RecycleSink(new(file),root,folder,default);
                    fileResult.PostDeleteItem(0x80,source,0x270008,source);
                    check("RC single-file recycle informational callback permits final verification",
                        fileResult.NativeResult==0x270008 && fileResult.Result==0 && fileResult.Output==file.Path && fileResult.ItemId!=null);
                    var moveResult=new RecycleSink(collision,root,folder,default);
                    moveResult.PostMoveItem(0,source,source,0,0x270008,source);
                    check("RC single-file restore informational callback permits final verification",
                        moveResult.NativeResult==0x270008 && moveResult.Result==0 && moveResult.Output==file.Path);
                    var pending=new RecycleSink(new(file),root,folder,default);
                    pending.PostDeleteItem(0x80,source,0x270010,source);
                    check("RC pending status cannot pass",pending.Result!=0);
                    var noItem=new RecycleSink(new(file),root,folder,default);
                    noItem.PostDeleteItem(0x80,source,0x270008,null);
                    check("RC informational status without returned item cannot pass",noItem.Result!=0);
                    fileResult.PostDeleteItem(0x80,source,0,source);
                    check("RC duplicate callback still invalidates verification",fileResult.Result<0);
                    var changed=new RecycleSink(new(file with {Size=file.Size+1}),root,folder,default);
                    check("F6 pre-callback rejects changed size",changed.PreDeleteItem(0x80,source)<0);
                }
                finally
                {
                    Marshal.ReleaseComObject(op);
                    Marshal.ReleaseComObject(copy);
                    Marshal.ReleaseComObject(source);
                }
            }
            catch (Exception ex) {failure=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure!=null) Console.WriteLine(failure);
        check("F6 native read-only registration and metadata",failure==null);
    }
}
