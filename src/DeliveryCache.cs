using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalSweep;

// Only the elevated process builds and holds the list. The parent cannot supply
// a script, a path or file IDs. An empty ID must never become a whole-store call.
internal static class DeliveryCache
{
    internal const string Id="delivery-clear";
    internal sealed record Entry(string Key,int Status,bool Pinned,long Bytes);
    internal sealed record Plan(string Root,Entry[] Files);
    private const string Inventory="""
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        $ns='root/Microsoft/Windows/DeliveryOptimization'
        $cfg=@(CimCmdlets\Get-CimInstance -Namespace $ns -ClassName MSFT_DeliveryOptimizationExtendedConfig -OperationTimeoutSec 10)
        if ($cfg.Count -ne 1 -or !$cfg[0].WorkingDirectory) { throw 'unknown cache root' }
        $root=[string]$cfg[0].WorkingDirectory
        $files=@(CimCmdlets\Get-CimInstance -Namespace $ns -ClassName MSFT_DeliveryOptimizationFile -OperationTimeoutSec 10)
        if ($files.Count -gt 16384) { throw 'too many transfers' }
        $seen=@{}
        $rows=@(foreach ($file in $files) {
            $key=[string]$file.FileId
            if ($key -cnotmatch '\A[A-Za-z0-9+/=_-]{1,128}\z' -or $seen.ContainsKey($key) -or
                $file.IsPinned -isnot [bool] -or [string]$file.Status -notmatch '\A[0-9]+\z' -or
                [string]$file.FileSizeInCache -notmatch '\A[0-9]+\z') { throw 'invalid transfer' }
            $seen[$key]=$true
            [pscustomobject]@{Key=$key;Status=[int]$file.Status;Pinned=$file.IsPinned;Bytes=[long]$file.FileSizeInCache}
        })
        """;
    private const string ListCommand="""
        [Console]::WriteLine((ConvertTo-Json -Compress -Depth 4 -InputObject @{Root=$root;Files=$rows}))
        """;
    private const string DeleteOne="""
        $id=$env:LS_FILE_ID
        if (!$id -or $id -cnotmatch '\A[A-Za-z0-9+/=_-]{1,128}\z' -or $root -cne $env:LS_CACHE_ROOT) { throw 'identity' }
        $hit=@($rows | Where-Object { $_.Key -ceq $id })
        if ($hit.Count -ne 1 -or $hit[0].Pinned -or $hit[0].Status -ne 1 -or
            $hit[0].Bytes -le 0 -or [string]$hit[0].Bytes -cne $env:LS_CACHE_BYTES) {
            [Console]::WriteLine('changed')
            exit 0
        }
        $result=CimCmdlets\Invoke-CimMethod -Namespace $ns -ClassName MSFT_DeliveryOptimizationFile -MethodName Delete -Arguments @{fileId=[string]$id;deletePinned=$false} -OperationTimeoutSec 10
        if ($null -ne $result -and $result.PSObject.Properties['ReturnValue'] -and $result.ReturnValue -ne 0) { throw 'failed' }
        [Console]::WriteLine('submitted')
        """;

    private static bool Eligible(Entry e)=>e.Status==1 && !e.Pinned && e.Bytes>0;
    private static bool Valid(string? key)=>key is {Length:>0 and <=128} && Regex.IsMatch(key,@"\A[A-Za-z0-9+/=_-]+\z");
    internal static Plan Validate(Plan plan)
    {
        if(string.IsNullOrWhiteSpace(plan.Root) || !Regex.IsMatch(plan.Root,@"\A[A-Za-z]:\\[^\\]") ||
            !string.Equals(Path.GetFullPath(plan.Root),plan.Root,StringComparison.Ordinal) ||
            plan.Files==null || plan.Files.Length>16384) throw new InvalidDataException("無法確認 Windows 快取位置或清單。");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in plan.Files)
            if(f==null || !Valid(f.Key) || !seen.Add(f.Key) || f.Status<0 || f.Bytes<0)
                throw new InvalidDataException("快取清單含有重複或無法核實的項目。");
        return plan;
    }

    internal static ProcessStartInfo Command(string? root=null,Entry? entry=null)
    {
        if((root==null)!=(entry==null) || entry!=null && (!Valid(entry.Key) || !Eligible(entry)))
            throw new InvalidOperationException();
        var info=MaintenanceCommand.StartInfo(new("delivery","","","",false,false));
        info.StandardOutputEncoding=Encoding.UTF8;
        info.ArgumentList[^1]=MaintenanceCommand.Header+"\n"+Inventory+"\n"+(entry==null ? ListCommand : DeleteOne);
        if(entry!=null)
        {
            info.Environment["LS_FILE_ID"]=entry.Key;
            info.Environment["LS_CACHE_BYTES"]=entry.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment["LS_CACHE_ROOT"]=root;
        }
        return info;
    }

    private static async Task<string> InvokeAsync(ProcessStartInfo start,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        token.ThrowIfCancellationRequested();
        using var process=Process.Start(start) ?? throw new IOException();
        var output=process.StandardOutput.ReadToEndAsync();
        var errors=process.StandardError.ReadToEndAsync();
        await MaintenanceService.WaitForReceipt(process.WaitForExitAsync(timeout.Token),output,errors,timeout.Token)
            .ConfigureAwait(false);
        if(process.ExitCode!=0 || !string.IsNullOrWhiteSpace(errors.Result)) throw new IOException();
        return output.Result.Trim();
    }

    private static async Task<Plan> ListAsync(CancellationToken token)
    {
        var json=await InvokeAsync(Command(),token).ConfigureAwait(false);
        return Validate(JsonSerializer.Deserialize<Plan>(json,
            new JsonSerializerOptions {RespectRequiredConstructorParameters=true}) ?? throw new IOException());
    }

    internal static async Task<Plan> ReadAsync(CancellationToken token)
    {
        var all=await ListAsync(token).ConfigureAwait(false);
        return all with { Files=all.Files.Where(Eligible).ToArray() };
    }

    internal static Task<MaintenanceResult> ClearAsync(Plan approved,CancellationToken token)=>
        SubmitAsync(approved,ListAsync,(entry,ct)=>InvokeAsync(Command(approved.Root,entry),ct),token);

    internal static async Task<MaintenanceResult> SubmitAsync(Plan approved,Func<CancellationToken,Task<Plan>> list,
        Func<Entry,CancellationToken,Task<string>> submit,CancellationToken token)
    {
        static MaintenanceResult Changed()=>new(Id,"Blocked",null,"清單或儲存位置已變更，未清除。請重新核對。");
        if(Validate(approved).Files.Length==0 || !approved.Files.All(Eligible)) return Changed();
        var now=Validate(await list(token).ConfigureAwait(false));
        var verified=now.Files.ToHashSet();
        if(now.Root!=approved.Root || !approved.Files.All(verified.Contains)) return Changed();
        var sent=new List<Entry>();
        foreach(var file in approved.Files)
        {
            token.ThrowIfCancellationRequested();
            var response=await submit(file,token).ConfigureAwait(false);
            if(response=="changed") break;
            if(response!="submitted") throw new IOException();
            sent.Add(file);
        }
        if(sent.Count==0) return Changed();
        var after=Validate(await list(token).ConfigureAwait(false));
        if(after.Root!=approved.Root) throw new IOException();
        var left=after.Files.Select(f=>f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed=sent.Where(f=>!left.Contains(f.Key)).ToArray();
        return Parse($"{Id}:{approved.Files.Length}:{removed.Length}:{removed.Sum(x=>x.Bytes)}");
    }

    internal static MaintenanceResult Parse(string receipt)
    {
        if(receipt.Split(':') is [Id,var count,var removed,var bytes] &&
            int.TryParse(count,out var n) && n is >0 and <=16384 &&
            int.TryParse(removed,out var done) && done>=0 && done<=n &&
            long.TryParse(bytes,out var amount) && amount>=done && (done>0 || amount==0) &&
            receipt==$"{Id}:{n}:{done}:{amount}")
            return new(Id,n==done ? "Completed" : "Unknown",0,
                $"已回讀 {done:N0} / {n:N0} 筆不再列出，原快取量 {Units.Format(amount)}。"+
                (n==done ? "" : "部分未完成，請核對 Windows 狀態，勿重送。"),receipt);
        return new(Id,"Unknown",null,"無法驗證 Windows 傳遞最佳化清除回執。");
    }
}
