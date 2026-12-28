using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class DuplicateGuardChecks
{
    internal static void Callback(TargetSpec selected,Action<string,bool> check)
    {
        var parent=Path.GetDirectoryName(selected.Path)!;
        var parentId=FileIdentity.Read(parent,directory:true)!.Value;
        var shell=ShellInterop.Parse(selected.Path);
        try
        {
            using var cancel=new CancellationTokenSource();
            bool duringCallback=false,receivedToken=false;
            bool Recheck(string path,CancellationToken token)
            {
                if(!duringCallback) return selected.VerifyPair!(path,token);
                receivedToken=token==cancel.Token;
                cancel.Cancel();
                // Simulate a successful final read racing with cancellation.
                return true;
            }
            var proof=ScopeProof.Capture(selected with {VerifyPair=Recheck},new(),default);
            var request=new WorkItem(proof.File){Proof=proof,Confirmed=true};
            var control=new RecycleSink(request,parent,parentId,default);
            check("D19 final callback accepts unchanged pair without scheduling an operation",
                control.PreDeleteItem(0x80,shell)==0 && control.Accepted);
            duringCallback=true;
            var sink=new RecycleSink(request,parent,parentId,cancel.Token);
            int result=sink.PreDeleteItem(0x80,shell);
            check("D19 Shell callback forwards the live token to the final pair read",receivedToken);
            check("D19 cancellation during successful final read vetoes Shell callback",
                cancel.IsCancellationRequested && result<0 && sink.Refused && !sink.Accepted);
        }
        finally {System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);}
    }

    internal static async Task Threshold(string root,string keep,string copy,Action<string,bool> check)
    {
        var page=new FilesPage();
        void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Settle()
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(!page.FileRoot.IsEnabled) await Task.Delay(10,timeout.Token);
        }
        page.Activate(root);
        Press(page.ScanFiles);
        await Settle();
        Press(page.DupeTab);
        page.DupeMin.Text="0";
        Press(page.FindCopies);
        await Settle();
        void Choose()
        {
            page.CopyList.SelectedItem=page.CopyList.Items.Cast<IndexedFile>().Single(f=>f.Path==keep);
            Press(page.KeepCopy);
        }
        Choose();
        check("D19 control review before threshold change",
            page.TryReviewedPath(copy,out var spec) && spec?.Reason.Contains(keep)==true);
        bool Blocked(string path)=>page.TryReviewedPath(path,out var target) && target==null;
        page.DupeMin.Text="2";
        check("D19 threshold edit clears review but preserves protection for both paths and parent",
            page.GroupList.Items.Count==0 && Blocked(keep) && Blocked(copy) && Blocked(root));
        check("D19 duplicate snapshot contains both members for the other cleanup entry points",
            page.DuplicatePaths.Order().SequenceEqual(new[]{keep,copy}.Order()));
        Press(page.FindCopies);
        await Settle();
        check("D19 higher threshold cannot release an earlier pair",Blocked(keep) && Blocked(copy));
        page.DupeMin.Text="0";
        Press(page.FindCopies);
        await Settle();
        Choose();
        check("D19 recomparison permits a fresh keeper without reverting to single-file review",
            Blocked(keep) && page.TryReviewedPath(copy,out var renewed) && renewed?.Reason.Contains(keep)==true);
        page.InvalidateResults();
        check("D19 explicit invalidation releases duplicate paths and clears rows",
            !page.TryReviewedPath(copy,out _) && !page.TryReviewedPath(keep,out _) && page.GroupList.Items.Count==0 &&
            page.DuplicatePaths.Length==0);
    }
}
