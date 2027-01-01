using LocalSweep;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static class StatusSettingsChecks
{
    private static StatusSnapshot Sample() => new(
        DateTimeOffset.Now,"Monitor fixture",3600,
        25,[20,30],8L<<30,4L<<30,[new(@"C:\","NTFS",100L<<30,50L<<30,true)],1000,2000,
        new(true,false,null,null,null),[new("LAN",1024,4096)],6,
        [new(1,"alpha",25,64L<<20),new(2,"beta",22,96L<<20),new(3,"gamma",18,128L<<20),
         new(4,"delta",10,80L<<20),new(5,"epsilon",5,32L<<20),new(71,"MemoryLeader",0,512L<<20)],[]);

    internal static async Task Run(Action<string,bool> check,Action<string,Window> save)
    {
        var snapshot=Sample();
        var window=new StatusWindow(_=>Task.FromResult(snapshot));
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            check("G1.1 normal memory fixture renders five CPU leaders without pressure warning",
                window.SystemInfo.Text.Contains(snapshot.Platform) && window.TopProcesses.Items.Count==5 &&
                snapshot.Processes.All(p=>p.Id!=71) && snapshot.MemoryPercent==50 && !window.MemoryAlert.IsVisible);

            var missing=new List<string>();
            if (window.FindName("MemoryLeader") is not TextBlock {IsVisible:true} leader ||
                !leader.Text.Contains("MemoryLeader") || !leader.Text.Contains("71") || !leader.Text.Contains("512"))
                missing.Add("working set leader outside CPU top five");
            if (window.FindName("MonitorSettings") is Expander {IsVisible:true} settings)
            {
                settings.IsExpanded=true;
                window.UpdateLayout();
            }
            else missing.Add("collapsible settings");
            if (window.FindName("SampleInterval") is not TextBox {IsVisible:true,Text:"1s"}) missing.Add("interval");
            if (window.FindName("CpuThreshold") is not TextBox {IsVisible:true,Text:"100"}) missing.Add("CPU threshold");
            if (window.FindName("CpuWindow") is not TextBox {IsVisible:true,Text:"5m"}) missing.Add("CPU duration");
            if (window.FindName("CpuAlerts") is not CheckBox {IsVisible:true,IsChecked:true}) missing.Add("CPU alerts");
            foreach (var name in new[]{"ApplySettings","SaveSnapshot","RecordStream"})
                if (window.FindName(name) is not Button {IsVisible:true,IsEnabled:true}) missing.Add(name);
            check("G1.1 monitor controls and memory leader"+(missing.Count==0 ? "" : " missing "+string.Join(", ",missing)),
                missing.Count==0);
            save("statusSettings",window);
            window.MonitorSettings.IsExpanded=false;
            window.TopProcesses.BringIntoView();
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            save("statusProcesses",window);
        }
        finally { window.Close(); }
        await Interact(check,save);
    }

    private static bool Matches(string json,StatusSnapshot snapshot)
    {
        using var document=JsonDocument.Parse(json);
        var expected=JsonSerializer.SerializeToElement(new
        {
            command="status",readOnly=true,result=snapshot,diagnostics=(object?)null
        });
        return JsonElement.DeepEquals(document.RootElement,expected);
    }

    private static string[] Lines(string path,bool recording=false)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,recording ? FileShare.ReadWrite : FileShare.None);
        using var reader=new StreamReader(file);
        var text=reader.ReadToEnd();
        if (!text.EndsWith('\n')) throw new InvalidDataException("G1.1 missing line terminator");
        return text[..^1].Split('\n');
    }

    private static async Task Interact(Action<string,bool> check,Action<string,Window> save)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","checks",Guid.NewGuid().ToString("N")))).FullName;
        string json=Path.Combine(root,"snapshot.json"), stream=Path.Combine(root,"stream.ndjson"),
            interrupted=Path.Combine(root,"interrupted.ndjson"), closing=Path.Combine(root,"closing.ndjson");
        string? chosen=null;
        var calls=new List<(CancellationToken Token,CpuWatch? Watch,TaskCompletionSource<StatusSnapshot> Reply)>();
        var window=new StatusWindow((token,watch)=>
        {
            var reply=new TaskCompletionSource<StatusSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls.Add((token,watch,reply));
            return reply.Task;
        },_=>chosen) {Width=590,Height=445};
        void Click(Button button)
        {
            if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("G1.1 unavailable "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        async Task Idle() => await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var gaps=new List<string>();
        bool Stale()=>window.FindName("StaleNotice") is TextBlock {IsVisible:true} notice &&
            notice.Text.Contains("過期") && notice.Text.Contains("秒");
        try
        {
            window.Show();
            window.MonitorSettings.IsExpanded=true;
            await Idle();
            var defaults=CommandRouter.Parse(["status","--watch"]);
            check("G1.1 CLI defaults and no export before the first sample",window.Settings==defaults &&
                calls.Count==1 && calls[0].Watch!=null && !window.SaveSnapshot.IsEnabled && !window.RecordStream.IsEnabled);
            foreach(var (interval,threshold,duration) in new[]{("0ms","100","1m"),("1s","NaN","1m"),("1s","100","25h")})
            {
                window.SampleInterval.Text=interval;
                window.CpuThreshold.Text=threshold;
                window.CpuWindow.Text=duration;
                Click(window.ApplySettings);
                check($"G1.1 invalid {interval}/{threshold}/{duration} preserves active sampling",
                    window.Settings==defaults && window.SettingsMessage.Text.Contains("未套用") &&
                    calls.Count==1 && !calls[0].Token.IsCancellationRequested);
            }
            window.SampleInterval.Text="1ms";
            window.CpuThreshold.Text="70.5";
            window.CpuWindow.Text="1m";
            Click(window.ApplySettings);
            var expected=CommandRouter.Parse(["status","--watch","--interval=1ms","--proc-cpu-threshold=70.5","--proc-cpu-window=1m"]);
            check("G1.1 settings reach the sampler and cancel the previous generation",window.Settings==expected &&
                calls.Count==2 && calls[0].Token.IsCancellationRequested && calls[1].Watch is { } watch &&
                watch.Check([(1,1L,"worker",71)],TimeSpan.Zero).Length==0 &&
                watch.Check([(1,1L,"worker",71)],TimeSpan.FromSeconds(59)).Length==0 &&
                watch.Check([(1,1L,"worker",71)],TimeSpan.FromMinutes(1)).Length==1);
            var first=Sample();
            var second=first with {CollectedAt=first.CollectedAt.AddSeconds(2),Platform="Second",AvailableMemoryBytes=0};
            calls[0].Reply.SetResult(first with {Platform="Stale"});
            calls[1].Reply.SetResult(first);
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                while(calls.Count<3) await Task.Delay(10,timeout.Token);
            check("G1.1 active interval accepts a second request and shows the latest generation",
                window.SystemInfo.Text.Contains(first.Platform) && ReferenceEquals(calls[1].Watch,calls[2].Watch));
            if(Stale()) gaps.Add("fresh sample marked stale");
            if(!window.MemoryLeader.Text.Contains("總工作集最大") ||
                window.FindName("ProcessBasis") is not TextBlock {IsVisible:true} basis || !basis.Text.Contains("總工作集"))
                gaps.Add("S2.1 total working set labels");
            Click(window.SaveSnapshot);
            Click(window.RecordStream);
            check("G1.1 cancel both file pickers without creating a file",
                !Directory.EnumerateFileSystemEntries(root).Any() && window.SaveStatus.Text.Contains("取消") &&
                window.StreamStatus.Text.Contains("取消"));
            chosen=json;
            Click(window.SaveSnapshot);
            var original=File.ReadAllText(json);
            check("G1.1 snapshot contains the complete CLI envelope and displayed sample",Matches(original,first));
            chosen=stream;
            Click(window.RecordStream);
            check("G1.1 stream publishes a complete line while recording",
                Lines(stream,true) is [var row] && Matches(row,first));
            // Leave the next request pending. A warning must not require another sample or emit a stream row.
            using(var limit=new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                while(!Stale() && !limit.IsCancellationRequested) await Task.Delay(40);
            if(!Stale() || calls.Count!=3 || Lines(stream,true).Length!=1) gaps.Add("S1.1 pending sample warning");
            window.MonitorSettings.IsExpanded=false;
            save("statusDelayed",window);
            Click(window.Pause);
            calls[2].Reply.SetResult(first with {Platform="Late"});
            await Idle();
            check("G1.1 pause suppresses a late response in the UI and stream",
                calls[2].Token.IsCancellationRequested && window.SystemInfo.Text.Contains(first.Platform) &&
                window.StreamStatus.Text.Contains("暫停") && Lines(stream,true).Length==1);
            if(Stale() || !window.Timestamp.Text.Contains("暫停")) gaps.Add("S1.1 pause");
            window.MonitorSettings.IsExpanded=true;
            window.SampleInterval.Text="24h";
            window.CpuWindow.Text="1ms";
            window.CpuAlerts.IsChecked=false;
            Click(window.ApplySettings);
            check("G1.1 applying settings while paused does not start sampling",
                calls.Count==3 && window.Settings==CommandRouter.Parse(["status","--watch","--interval=24h",
                    "--proc-cpu-threshold=70.5","--proc-cpu-window=1ms","--proc-cpu-alerts=false"]));
            Click(window.Pause);
            check("G1.1 resume without alerts starts without a CPU watch",calls.Count==4 && calls[3].Watch==null);
            calls[3].Reply.SetResult(second);
            await Idle();
            if(Stale() || !window.Timestamp.Text.Contains("更新於")) gaps.Add("S1.1 recovery");
            check("G1.1 high memory keeps both the diagnosis and independent leader",
                window.MemoryAlert.IsVisible && window.MemoryLeader.Text.Contains("MemoryLeader") &&
                window.SystemInfo.Text.Contains(second.Platform));
            window.MonitorSettings.IsExpanded=false;
            save("statusRecording",window);
            Click(window.RecordStream);
            check("G1.1 stop releases two complete NDJSON samples in order",
                Lines(stream) is [var a,var b] && Matches(a,first) && Matches(b,second));
            Click(window.Pause);
            check("G1.1 a paused snapshot can be saved but cannot start a recording",
                window.SaveSnapshot.IsEnabled && !window.RecordStream.IsEnabled);
            Click(window.Pause);
            calls[^1].Reply.SetResult(second with {CollectedAt=DateTimeOffset.Now.AddHours(-1)});
            await Idle();
            if(Stale()) gaps.Add("S1.1 24h interval");
            var originalStream=File.ReadAllBytes(stream);
            Click(window.RecordStream);
            chosen=json;
            Click(window.SaveSnapshot);
            check("G1.1 neither export overwrites a file on a name collision",
                File.ReadAllText(json)==original && File.ReadAllBytes(stream).SequenceEqual(originalStream) &&
                window.SaveStatus.Text.Contains("失敗") && window.StreamStatus.Text.Contains("無法"));
            chosen=interrupted;
            Click(window.RecordStream);
            window.MonitorSettings.IsExpanded=true;
            window.UpdateLayout();
            Click(window.ApplySettings);
            calls[^1].Reply.SetException(new IOException("Synthetic sample failure"));
            await Idle();
            if(Stale()) gaps.Add("S1.1 interruption");
            check("G1.1 a failed sample ends recording and disables stale exports",
                Lines(interrupted).Length==1 && !window.SaveSnapshot.IsEnabled && !window.RecordStream.IsEnabled &&
                window.Timestamp.Text.Contains("中斷"));
            Click(window.Pause);
            calls[^1].Reply.SetResult(new(default,"Recovered",0,null,[],null,null,[],null,null,
                new(null,null,null,null,null),[],0,[],[]));
            await Idle();
            check("G1.1 recovery clears a missing leader and restarts without auto-recording",
                window.MemoryLeader.Text.Contains("無可用資料") && !window.MemoryAlert.IsVisible &&
                window.RecordStream.IsEnabled && Lines(interrupted).Length==1);
            if(!window.MemoryLeader.Text.Contains("總工作集")) gaps.Add("S2.1 unavailable leader label");
            window.SampleInterval.Text="1ms";
            Click(window.ApplySettings);
            calls[^1].Reply.SetResult(first with {CollectedAt=DateTimeOffset.Now.AddSeconds(-5)});
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                while(calls[^1].Reply.Task.IsCompleted) await Task.Delay(10,timeout.Token);
            if(!Stale()) gaps.Add("S1.1 late snapshot");
            calls[^1].Reply.SetResult(second with {CollectedAt=DateTimeOffset.Now});
            await Idle();
            if(Stale() || !window.SystemInfo.Text.Contains("Second")) gaps.Add("S1.1 automatic recovery");
            check("S1.1 freshness and S2.1 total working set"+(gaps.Count==0 ? "" : " missing "+string.Join(", ",gaps)),gaps.Count==0);
            chosen=closing;
            Click(window.RecordStream);
        }
        finally { window.Close(); }
        check("G1.1 closing cancels active sampling and releases the stream",
            calls[^1].Token.IsCancellationRequested && Lines(closing).Length==1);
    }
}
