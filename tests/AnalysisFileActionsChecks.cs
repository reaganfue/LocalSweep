using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LocalSweep;

internal static class AnalysisFileActionsChecks
{
    internal static async Task Run(MainWindow win,Action<bool,string> check,Action<ButtonBase> click,
        Action<string,Window> save,Func<Task> wait)
    {
        var page=win.FilesView;
        var list=page.LargeList;
        var sent=new List<ProcessStartInfo>();
        var revealed=new List<string[]>();
        page.FileActions=new AnalysisFileActions(sent.Add,revealed.Add);
        string root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","actions",
            Guid.NewGuid().ToString("N")))).FullName;
        string Write(string name,string text)
        {
            var path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text);
            return path;
        }
        var docs=Enumerable.Range(0,21).Select(i=>Write($"file{i:D2}.TXT",$"文件 {i}")).ToArray();
        var first=Write("項目, A & B.txt","<Tag>預覽</Tag>");
        var copy=Write(@"folder\copy.txt","<Tag>預覽</Tag>");
        var last=Write(@"folder\other.log","測試");
        var invalid=Write("invalid.txt","abc\0def");
        var invalidUtf8=Path.Combine(root,"bad.txt");
        File.WriteAllBytes(invalidUtf8,[0xC3,0x28]);
        var exact=Write("exact.txt",new string('b',65536));
        var marked=Write("other.json","{\"id\":42}");
        var archive=Write("archive.zip","Archive");
        var blocked=Write(@".ssh\private.txt","private");
        var dangerous=new[]{"test.txt.exe","test.ps1","test.lnk","test.url","test.cmd","test.docm"}
            .Select(n=>Write(n,n)).ToArray();
        var large=Write("long.txt",new string('x',65535)+"中"+new string('y',3000));
        var utf16=Path.Combine(root,"unicode.txt");
        File.WriteAllText(utf16,"含中文\r\n第二行",Encoding.Unicode);
        var empty=Write("empty.txt","");
        var different=Write("changed.txt","before");
        click(page.LargeTab);
        page.FileRoot.Text=root;
        page.LargeMin.Text="0";
        click(page.ScanFiles);
        await wait();
        var rows=list.Items.Cast<IndexedFile>().ToDictionary(item=>item.Path);
        void Select(params string[] paths)
        {
            list.UnselectAll();
            foreach(var path in paths) list.SelectedItems.Add(rows[path]);
        }
        void Force(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
        async Task Run(Button button)
        {
            click(button);
            await wait();
        }
        Select(first,copy,last);
        foreach(var key in new[]{Key.O,Key.F,Key.P,Key.Enter})
            page.PathQuery.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(page),
                Environment.TickCount,key){RoutedEvent=Keyboard.KeyDownEvent});
        await wait();
        check(sent.Count==0 && revealed.Count==0 && win.OwnedWindows.Count==0 && list.SelectedItems.Count==3,
            "analyze.open keyboard input in the search field never triggers a file action");
        check(page.OpenFiles.IsEnabled && page.RevealFiles.IsEnabled && !page.PreviewFile.IsEnabled &&
            !page.ReviewSelected.IsEnabled && page.ReviewedFile==null && page.ReviewedTarget==null &&
            page.ActionStatus.Text.Contains("3") && page.ActionStatus.Text.Contains("B") &&
            sent.Count==0 && revealed.Count==0,"analyze.open selecting three never invokes or arms single-file actions");
        save("multiselect",win);
        await Run(page.OpenFiles);
        check(sent.Select(item=>item.FileName).Order().SequenceEqual(new[]{first,copy,last}.Order()) &&
            sent.All(item=>item.Verb=="open" && item.UseShellExecute && item.Arguments=="" && item.ArgumentList.Count==0),
            "analyze.open only three exact literal paths go to the default application");
        await Run(page.RevealFiles);
        check(sent.Count==3 && revealed.Count==2 && revealed.Any(r=>r.SequenceEqual([first])) &&
            revealed.Any(r=>r.Order().SequenceEqual(new[]{copy,last}.Order())),
            "analyze.open Explorer selects exactly the requested items grouped by directory");
        page.PathQuery.Text="other.log";
        Force(page.OpenFiles);
        await wait();
        check(list.SelectedItems.Count==0 && !page.OpenFiles.IsEnabled && list.Items.Count==1 && sent.Count==3,
            "analyze.open filtering drops all prior selections and rejects a queued open");
        page.PathQuery.Clear();
        await wait();
        sent.Clear();
        revealed.Clear();
        var guard=page.CanStart;
        page.CanStart=()=>false;
        Select(first);
        await Run(page.OpenFiles);
        check(sent.Count==0 && page.ActionStatus.Text.Contains("等候"),
            "analyze.open busy host explains why no item was handed off");
        page.CanStart=guard;
        Select(archive);
        check(page.RevealFiles.IsEnabled && !page.OpenFiles.IsEnabled && !page.PreviewFile.IsEnabled,
            "analyze.open archive can be located without opening or rendering it");
        Select(marked);
        check(page.RevealFiles.IsEnabled && !page.OpenFiles.IsEnabled && page.PreviewFile.IsEnabled,
            "analyze.preview structured text can be viewed without an external application");
        var separate=await FileInventory.ScanAsync(root,null,default);
        var same=Array.FindIndex(separate.Files,row=>row.Path==first);
        var current=separate.Files[same];
        var old=rows[first];
        var refused=await page.FileActions.RunAsync(AnalysisAction.Open,separate,[old],new(),default);
        check(current==old && !ReferenceEquals(current,old) && sent.Count==0 && refused.Message.Contains("掃描"),
            "analyze.open rejects even a byte-for-byte equivalent row from a previous scan");
        // Simulate a replacement with matching size, timestamps, attributes and name, varying only the original file ID.
        var replaced=current with { Identity=rows[copy].Identity };
        separate.Files[same]=replaced;
        foreach(var action in Enum.GetValues<AnalysisAction>())
        {
            var result=await page.FileActions.RunAsync(action,separate,[replaced],new(),default);
            check(sent.Count==0 && revealed.Count==0 && result.Text==null && result.Message.Contains("掃描"),
                "analyze.open changed identity despite same metadata refused "+action);
        }
        separate.Files[same]=current;
        check(AnalysisFileActions.BlockReason(AnalysisAction.Reveal,
            [current with {Attributes=current.Attributes|FileAttributes.ReparsePoint}],new())!=null,
            "analyze.open refuses a reparse-point attribute");
        var direct=await page.FileActions.RunAsync(AnalysisAction.Preview,separate,[current],new(),default);
        check(direct.Text=="<Tag>預覽</Tag>","analyze.preview control current inventory and identity succeeds");
        var rejected=await page.FileActions.RunAsync(AnalysisAction.Preview,separate,[current,
            separate.Files.Single(row=>row.Path==copy)],new(),default);
        check(rejected.Text==null,"analyze.preview service enforces single selection independently of the UI");
        Select(docs);
        Force(page.OpenFiles);
        Force(page.RevealFiles);
        await wait();
        check(!page.OpenFiles.IsEnabled && !page.RevealFiles.IsEnabled && sent.Count==0 &&
            revealed.Count==0 && page.ActionStatus.Text.Contains("20"),"analyze.open 21 selections reject the entire request");
        Select(docs[..20]);
        await Run(page.OpenFiles);
        await Run(page.RevealFiles);
        check(sent.Count==20 && revealed.Single().Length==20,"analyze.open exactly twenty are allowed");
        sent.Clear();
        revealed.Clear();
        foreach(string path in dangerous.Append(blocked))
        {
            Select(first,path);
            Force(page.OpenFiles);
            Force(page.RevealFiles);
            await wait();
            check(!page.OpenFiles.IsEnabled && !page.RevealFiles.IsEnabled && sent.Count==0 && revealed.Count==0,
                "analyze.open protected or disallowed member prevents a partial selection "+Path.GetFileName(path));
        }
        Select(first);
        var excluded=new Exclusions();
        excluded.Add(first);
        page.Activate(root,excluded);
        await wait();
        Select(first);
        check(!page.OpenFiles.IsEnabled && !page.RevealFiles.IsEnabled && !page.PreviewFile.IsEnabled,
            "analyze.open current exclusions apply to every action");
        page.Activate(root,new Exclusions());
        await wait();
        Select(first,different);
        File.AppendAllText(different,"+changed");
        await Run(page.OpenFiles);
        await Run(page.RevealFiles);
        check(sent.Count==0 && revealed.Count==0 && page.ActionStatus.Text.Contains("掃描"),
            "analyze.open preflight rejects a changed second item before any shell call");
        Select(different);
        await Run(page.PreviewFile);
        check(page.ActionStatus.Text.Contains("掃描"),"analyze.preview changed files require a new scan");
        Select(invalid);
        await Run(page.PreviewFile);
        check(page.ActionStatus.Text.Contains("文字"),"analyze.preview embedded NUL is rejected");
        Select(invalidUtf8);
        await Run(page.PreviewFile);
        check(page.ActionStatus.Text.Contains("UTF-8"),"analyze.preview malformed UTF-8 is rejected");
        async Task Preview(string path,string expected,bool clipped=false)
        {
            Select(path);
            click(page.PreviewFile);
            Window? dialog=null;
            for(int i=0;i<200 && dialog==null;i++)
            {
                await Task.Delay(20);
                dialog=win.OwnedWindows.Cast<Window>().SingleOrDefault(child=>child.IsVisible);
            }
            try
            {
                check(dialog?.FindName("PreviewText") is TextBox { IsReadOnly:true } box && box.Text==expected &&
                    dialog.FindName("PreviewStatus") is TextBlock status && status.Text.Contains("截斷")==clipped,
                    "analyze.preview literal read-only text and correct truncation "+Path.GetFileName(path));
                if(dialog!=null && path==first) save("analysisPreview",dialog);
            }
            finally { dialog?.Close(); }
            await wait();
        }
        await Preview(first,"<Tag>預覽</Tag>");
        await Preview(utf16,"含中文\r\n第二行");
        await Preview(large,new string('x',65535),true);
        await Preview(exact,new string('b',65536));
        await Preview(empty,"");
        check(sent.Count==0 && revealed.Count==0,"analyze.preview preview uses no external handler");
        Select(first);
        click(page.OpenFiles);
        click(page.CancelFiles);
        await wait();
        check(sent.Count==0 && page.ActionStatus.Text.Contains("取消"),"analyze.open cancel before dispatch");
        click(page.OpenFiles);
        click(win.NavHome);
        await wait();
        click(win.NavFiles);
        await wait();
        check(sent.Count==0 && !page.IsReading,"analyze.open navigation cancels the pending handoff");
        using var stop=new CancellationTokenSource();
        var onlyOne=new AnalysisFileActions(info=>{sent.Add(info);stop.Cancel();},revealed.Add);
        var partial=await onlyOne.RunAsync(AnalysisAction.Open,separate,
            [current,separate.Files.Single(row=>row.Path==copy)],new(),stop.Token);
        check(sent.Count==1 && partial.Message.Contains("1 / 2") && partial.Message.Contains("取消"),
            "analyze.open cancellation after one handoff stops the remainder and preserves the count");
        sent.Clear();
        page.FileActions=new AnalysisFileActions(info=>
        {
            if(sent.Count>0) throw new System.ComponentModel.Win32Exception();
            sent.Add(info);
        },revealed.Add);
        Select(first,copy,last);
        await Run(page.OpenFiles);
        check(sent.Count==1 && page.ActionStatus.Text.Contains("1") && page.ActionStatus.Text.Contains("失敗"),
            "analyze.open stop at shell failure and report the prior handoff");
        click(page.DupeTab);
        page.DupeMin.Text="0";
        click(page.FindCopies);
        await wait();
        page.CopyList.SelectedIndex=0;
        click(page.KeepCopy);
        string keeper=page.Keeper.Text;
        page.CopyList.SelectedIndex=1;
        check(page.ReviewedTarget!=null,"analyze.open control single duplicate remains reviewable");
        page.CopyList.SelectedItems.Add(page.CopyList.Items[0]);
        Force(page.KeepCopy);
        check(page.Keeper.Text==keeper && page.ReviewedTarget==null && !page.KeepCopy.IsEnabled &&
            !page.ReviewSelected.IsEnabled && !page.ReviewCopies.IsEnabled && page.ReviewedCopies.Length==0 &&
            page.OpenFiles.IsEnabled && !page.PreviewFile.IsEnabled && page.CopyList.ActualHeight>0,
            "analyze.open multiple duplicates never replace the keeper or arm any review");
        save("duplicatesSelected",win);
        page.CopyList.SelectedItems.Remove(page.CopyList.Items[0]);
        check(page.ReviewedTarget?.VerifyPair!=null && page.ReviewCopies.IsEnabled,
            "analyze.open leaving multiselection retains the original keeper and pair proof");
        click(page.LargeTab);
        Select(first);
        click(page.OpenFiles);
        page.PathQuery.Text="file01";
        await wait();
        check(sent.Count==1 && list.SelectedItems.Count==0,"analyze.open a filter edit cancels a pending handoff");
        page.PathQuery.Clear();
        await wait();
    }
}
