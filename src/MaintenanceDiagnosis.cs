namespace LocalSweep;

internal sealed record DiagnosisEntry(string Id,string Name,string State,bool Attention,string Detail);
internal sealed record DiagnosisReport(DateTimeOffset CheckedAt,bool Cancelled,DiagnosisEntry[] Checks)
{
    public int Completed=>Checks.Count(x=>x.State=="Completed");
    public int Attention=>Checks.Count(x=>x.Attention);
    public int Incomplete=>Checks.Length-Completed;
    public string Summary=>(Cancelled ? "已取消　" : "")+
        $"完成 {Completed} / {Checks.Length} 項　需留意 {Attention} 項　未完成 {Incomplete} 項";
}

internal static class MaintenanceDiagnosis
{
    private static readonly (string Id,string Name)[] Checks=
        [("disk-health","磁碟健康"),("startup","啟動項目"),("windows-update","Windows Update")];

    // These checks are independent and never require a change, consent or elevation.
    // Do not reuse the selected maintenance batch or its stop-on-first-failure policy.
    private static Task<MaintenanceResult> Read(string id,CancellationToken token)=>
        MaintenanceService.RunSelectedAsync(id,null,false,true,token);

    internal static async Task<DiagnosisReport> RunAsync(CancellationToken token,
        Func<string,CancellationToken,Task<MaintenanceResult>>? read=null,Action<string>? progress=null)
    {
        var entries=new List<DiagnosisEntry>();
        bool cancelled=false;
        foreach(var (id,name) in Checks)
        {
            if(cancelled || token.IsCancellationRequested)
            {
                cancelled=true;
                entries.Add(new(id,name,"Skipped",false,"已停止，未檢查。"));
                continue;
            }
            progress?.Invoke($"正在診斷 {entries.Count+1} / {Checks.Length}　{name}");
            MaintenanceResult result;
            try
            {
                token.ThrowIfCancellationRequested();
                result=await (read ?? Read)(id,token);
                if(result.Id!=id) result=new(id,"Unknown",null,"回覆項目不符，請重新檢查。");
                if(token.IsCancellationRequested && result.State=="Completed")
                    result=new(id,"Cancelled",null,"已取消診斷。");
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested)
            {
                result=new(id,"Cancelled",null,"已取消診斷。");
            }
            catch(Exception e)
            {
                result=new(id,"Failed",null,$"無法完成診斷（{e.GetType().Name}），請稍後再試。");
            }
            var entry=Describe(name,result);
            entries.Add(entry);
            cancelled=entry.State=="Cancelled" || token.IsCancellationRequested;
        }
        return new(DateTimeOffset.Now,cancelled,entries.ToArray());
    }

    private static DiagnosisEntry Describe(string name,MaintenanceResult result)
    {
        var (id,state,_,detail,evidence)=result;
        bool attention=false;
        if(state is "Completed" or "Unknown" && evidence!=null)
        {
            var parts=evidence.Split(':');
            if(id=="disk-health" && parts is ["disk-health",_,_,var warn,var bad,_])
                attention=warn!="0" || bad!="0";
            if(state=="Completed" && id=="windows-update")
            {
                attention=parts is ["windows-update",not "0",_];
                detail+=" 僅查離線目錄，資料可能過時。"+(attention ? "請在 Windows Update 確認。" : "");
            }
            if(state=="Completed" && id=="startup") detail+=" 可在工作管理員查看啟動應用程式。";
        }
        return new(id,name,state,attention,detail);
    }

    internal static string Label(DiagnosisEntry entry)=>entry.State switch
    {
        "Completed"=>entry.Attention ? "需留意" : "已檢查",
        "Cancelled"=>"已取消","Skipped"=>"未檢查","Blocked"=>"未執行","Failed"=>"失敗",
        _=>entry.Attention ? "需留意，部分不明" : "無法確認"
    };
}
