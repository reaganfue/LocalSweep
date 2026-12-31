using System.IO;

namespace LocalSweep;

// These operations are never part of scan results, the recycle flow, CLI writes or maintenance batches.
internal static class OwnerCache
{
    internal static bool IsOwner(string id)=>id is "npm" or "pnpm" or DeliveryCache.Id;

    internal static MaintenanceItem[] Choices()=>
    [
        new("npm","npm 下載快取","交給 npm 清除本機下載快取。下次安裝可能需要重新下載。永久清除，無法復原。",
            "npm cache clean --force",true,false),
        new("pnpm","pnpm 未使用套件","由 pnpm 判斷哪些套件未被使用。下次安裝可能需要重新下載。永久清除，無法復原。",
            "pnpm store prune",true,false),
        new(DeliveryCache.Id,"Windows 傳遞最佳化","只交給 Windows 移除檢查時已完成且未釘選的快取。保留下載中、分享中及釘選項目。永久清除，無法復原。",
            "MSFT_DeliveryOptimizationFile.Delete · 逐筆檢查",true,true)
    ];

    internal static string? Restriction(string id,Exclusions? exclusions,bool admin)
    {
        if(!IsOwner(id) || exclusions==null) return "無法核對排除清單，未開放快取清除。";
        if(id==DeliveryCache.Id)
            return exclusions.Entries.Length>0 ? "Windows 服務無法保證套用排除清單。已有排除項目，保留快取。" : null;
        return admin ? "套件工具限一般使用者權限，無法從管理員模式執行。" : null;
    }
}

internal static partial class MaintenanceService
{
    internal static async Task<MaintenanceResult> RunCacheAsync(string id,Exclusions? exclusions,bool allowChanges,
        Func<MaintenanceItem,bool> confirm,CancellationToken token,Func<Task<bool>>? permit=null)
    {
        MaintenanceResult Block(string reason)=>new(id,"Blocked",null,reason);
        MaintenanceResult Cancel()=>new(id,"Cancelled",null,"已取消，沒有清除快取。");
        var item=OwnerCache.Choices().SingleOrDefault(i=>i.Id==id);
        if(item==null || !allowChanges) return Block("僅限從進階快取核對並確認一項操作。");
        if(Interlocked.CompareExchange(ref busy,1,0)!=0) return Block("尚有執行中的工作。");
        bool committed=false;
        try
        {
            string? Guard()=>Restriction(item,allowChanges,Admin(),null) ?? OwnerCache.Restriction(id,exclusions,Admin());
            if(Guard() is {} reason) return Block(reason);
            token.ThrowIfCancellationRequested();
            DeliveryCache.Plan? delivery=null;
            OwnerCacheNode.Plan? node=null;
            string scope;
            if(id==DeliveryCache.Id)
            {
                delivery=await DeliveryCache.ReadAsync(token);
                if(delivery.Files.Length==0) return Block("沒有符合條件的傳遞最佳化快取。");
                scope=$"本次清單共 {delivery.Files.Length:N0} 筆，快取量 {Units.Format(delivery.Files.Sum(x=>x.Bytes))}。";
            }
            else
            {
                node=await Task.Run(()=>OwnerCacheNode.PrepareAsync(id,exclusions!,token),token);
                scope=$"{node.Root}\n盤點 {Units.Format(node.Bytes)}，實際移除量由工具決定。";
            }
            token.ThrowIfCancellationRequested();
            if(!confirm(item with {Impact=item.Impact+"\n\n"+scope})) return Cancel();
            if(permit!=null && !await permit()) return Cancel();
            token.ThrowIfCancellationRequested();
            if(Guard() is {} denied) return Block(denied);
            committed=true;
            var result=delivery!=null ? await DeliveryCache.ClearAsync(delivery,token) :
                await Task.Run(()=>OwnerCacheNode.ClearAsync(node!,exclusions!,token));
            if(result.State=="Unknown") unresolved=true;
            return result;
        }
        catch(OperationCanceledException) when(!committed && token.IsCancellationRequested) { return Cancel(); }
        catch(Exception ex)
        {
            if(!committed) return Block(ex is InvalidDataException ? ex.Message :
                $"無法完整核對快取（{ex.GetType().Name}），未送出清除。");
            unresolved=true;
            return new(id,"Unknown",null,"未取得完整回執，可能已移除部分快取。請先檢查原工具，勿重送。");
        }
        finally { Interlocked.Exchange(ref busy,0); }
    }
}
