using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class DiagnosisChecks
{
    private static string Name(string value)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    internal static string Pair=>$"disk-list:2:0,Healthy,{Name("System SSD")}|7,Warning,{Name("資料碟")}";
    internal static void Core(Action<string,bool> check)
    {
        var pair=MaintenanceCommand.Parse("disk-health",Pair);
        check("M1.1 exact label, identity, warning, advice and legacy evidence",pair.State=="Completed" &&
            pair.Detail.Contains("System SSD") && pair.Detail.Contains("資料碟") && pair.Detail.Contains("7") &&
            pair.Detail.Contains("警告") && pair.Detail.Contains("備份") && pair.Evidence=="disk-health:2:1:1:0:0");
        var mixed=MaintenanceCommand.Parse("disk-health","disk-list:2:2,Unknown,|3,Unhealthy,"+Name("Drive"));
        check("M1.1 unknown does not hide unhealthy disk",mixed.State=="Unknown" &&
            mixed.Detail.Contains("異常") && mixed.Detail.Contains("Drive") && mixed.Evidence=="disk-health:2:0:0:1:1");
        foreach(string bad in new[]{"disk-list:0:","disk-list:1:2,Healthy,%%%","disk-list:2:3,Healthy,",
            "disk-list:1:3,Healthy,"+Name("ok\nFake result"),"disk-list:1:1,Healthy,/w==","disk-list:1:a,Healthy,",
            "disk-list:2:4,Healthy,|4,Healthy,","disk-list:1:1,missing,"})
            check("M1.1 malformed disk receipt refused",MaintenanceCommand.Parse("disk-health",bad) is {State:"Unknown",Evidence:null});
        check("M1.1 original disk receipt contract retained",
            MaintenanceCommand.Parse("disk-health","disk-health:1:1:0:0:0") is {State:"Completed",Evidence:"disk-health:1:1:0:0:0"});
        bool Accepts(params string[] values)
        {
            try {CommandRouter.Parse(values);return true;}
            catch(ArgumentException){return false;}
        }
        check("M1.2 explicit read-only CLI diagnosis accepted",Accepts("optimize","--diagnose","--json"));
        check("M1.2 diagnose never mixed into GUI or write routes",!Accepts("optimize","--diagnose","--gui") &&
            !Accepts("clean","--diagnose") && !Accepts("optimize","--diagnose","--diagnose"));
    }

    internal static async Task Sequence(Action<string,bool> check)
    {
        var partial=await MaintenanceDiagnosis.RunAsync(default,(id,_)=>id switch
        {
            "disk-health"=>throw new IOException(),
            "startup"=>Task.FromResult(new MaintenanceResult("dns","Completed",0,"BAD")),
            _=>Task.FromResult(MaintenanceCommand.Parse(id,"windows-update:0:0"))
        });
        check("M1.2 continue after failure, reject wrong id, zero updates not an alert",
            partial is {Completed:1,Incomplete:2,Attention:0} &&
            partial.Checks is [{State:"Failed"},{State:"Unknown"},{State:"Completed"}]);
        int calls=0;
        using var stop=new CancellationTokenSource();
        var stopped=await MaintenanceDiagnosis.RunAsync(stop.Token,(id,_)=>{
            if(++calls==2) stop.Cancel();
            return Task.FromResult(id=="disk-health" ? MaintenanceCommand.Parse(id,Pair) :
                new MaintenanceResult(id,"Completed",0,"stale"));
        });
        check("M1.2 cancellation preserves previous warning, drops late success, skips next",calls==2 &&
            stopped is {Cancelled:true,Completed:1,Attention:1} &&
            stopped.Checks is [{Attention:true},{State:"Cancelled"},{State:"Skipped"}]);
        check("M1.2 default CLI plan unaffected",!CommandRouter.Parse(["optimize","--dry-run"]).Diagnose);
    }

    internal static async Task Window(Action<bool,string> check,Action<string,Window> save)
    {
        var data=new MaintenancePreview(DateTimeOffset.Now,false,true,600,8589934592,4294967296,[],[],
            [new("disk-health","磁碟健康","檢查所有磁碟","Get-PhysicalDisk",false,false),
             new("startup","啟動項目","僅統計","Run",false,false),
             new("windows-update","Windows Update","只查離線目錄","Offline",false,false),
             new("dns","重新整理 DNS","","",true,true),new("dism","DISM","","",false,true)]);
        var calls=new List<string>();
        var gate=new TaskCompletionSource<MaintenanceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancel=false;
        string? export=null;
        async Task<MaintenanceResult> Read(string id,CancellationToken token)
        {
            calls.Add(id);
            if(cancel) await Task.Delay(Timeout.Infinite,token);
            return id switch
            {
                "disk-health"=>await gate.Task.WaitAsync(token),
                "startup"=>new(id,"Completed",0,"Run 登錄 3 項，個人啟動資料夾 1 個檔案。","startup:3:1"),
                "windows-update"=>MaintenanceCommand.Parse(id,"windows-update:2:1"),
                _=>throw new Exception("unexpected request")
            };
        }
        var view=new MaintenanceWindow(false,()=>data,(_,_,_)=>throw new Exception("unexpected UAC"))
            {DiagnosticRead=Read,SaveReport=(_,value)=>export=JsonSerializer.Serialize(value)};
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        try
        {
            view.Show();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(view.Tasks.Items.Count==0) await Task.Delay(10,timeout.Token);
            check(view.FindName("Diagnose") is Button {IsVisible:true,IsEnabled:true},"M1.2 visible one-click read-only diagnostics");
            Click(view.Diagnose);
            Click(view.Diagnose);
            check(calls is ["disk-health"] && !view.Diagnose.IsEnabled && view.Cancel.IsVisible &&
                !view.Tasks.IsEnabled && view.State.Text.Contains("1 / 3"),"M1.2 only one start, progress and cancel");
            gate.SetResult(MaintenanceCommand.Parse("disk-health",Pair));
            while(!view.Diagnose.IsEnabled) await Task.Delay(10,timeout.Token);
            check(calls is ["disk-health","startup","windows-update"] && view.DiagnosisPanel.IsVisible &&
                view.DiagnosisSummary.Text.Contains("需留意 2") && view.DiagnosisSummary.Text.Contains("3 / 3") &&
                view.DiagnosisText.Text.Contains("資料碟") && view.DiagnosisText.Text.Contains("備份") &&
                view.DiagnosisText.Text.Contains("離線") && view.DiagnosisText.Text.Contains("工作管理員") &&
                view.CompletedResults.Count==3,"M1.2 fixed three results including warnings, no UAC");
            save("oneClickDiagnosis",view);
            Click(view.ExportDiagnosis);
            var report=await CommandRouter.Report(CommandRouter.Parse(["optimize","--diagnose","--json"]),
                new LocalArchive(Path.Combine("artifacts","unused-"+Guid.NewGuid().ToString("N"))),default,diagnosticRead:Read);
            var saved=JsonDocument.Parse(export!).RootElement;
            check(saved.GetProperty("readOnly").GetBoolean() &&
                saved.GetProperty("result").GetProperty("Checks").GetRawText()==JsonSerializer.Serialize(((DiagnosisReport)report).Checks),
                "M1.2 GUI export and CLI same checked results");
            Click(view.BackToTasks);
            check(view.History.Text.Contains("資料碟") && view.TaskDetails.IsVisible,"M1.2 history retains the diagnosis");
            calls.Clear();
            cancel=true;
            Click(view.Diagnose);
            Click(view.Cancel);
            while(!view.Diagnose.IsEnabled) await Task.Delay(10,timeout.Token);
            check(calls is ["disk-health"] && view.DiagnosisSummary.Text.Contains("已取消") &&
                view.DiagnosisText.Text.Contains("未檢查") && view.DiagnosisSummary.Text.Contains("0 / 3"),
                "M1.2 cancel stops remaining tasks and replaces prior success");
            Click(view.CacheOptions);
            check(!view.Diagnose.IsVisible && !view.DiagnosisPanel.IsVisible,"M1.2 cache mode isolated");
            while(!view.Tasks.IsEnabled) await Task.Delay(10,timeout.Token);
        }
        finally {view.Close();}
    }
}
