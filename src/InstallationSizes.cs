namespace LocalSweep;

// Capacity belongs to the report. Only the unmodified registration is allowed
// to participate in Current, Absent, reservation, dispatch and residue checks.
internal static class InstallationSizes
{
    internal const long EstimateLimit=10L*1024*1024*1024;
    internal static string? Scope(Exclusions? excluded)=>excluded==null ? null :
        string.Join('\0',excluded.Entries)+"|"+string.Join('\0',ProtectedPaths.NoReadRoots);

    internal static RemovalCatalog Apply(RemovalCatalog source,Exclusions? excluded,CancellationToken token,
        Func<RemovalItem,Exclusions,CancellationToken,long?>? measure=null)
    {
        var display=new Dictionary<RemovalItem,RemovalItem>();
        string? scope=Scope(excluded);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        foreach(var item in source.Items.Distinct())
        {
            token.ThrowIfCancellationRequested();
            display[item]=Describe(item);
        }
        token.ThrowIfCancellationRequested();
        return new(source,display,scope);

        RemovalItem Describe(RemovalItem item)
        {
            if(item.SizeBytes is >0 and <=EstimateLimit)
                return item with {SizeNote="登錄估值，實際占用可能不同。"};
            RemovalItem Unknown(string reason)=>item with {SizeBytes=null,SizeNote=reason};
            if(excluded==null) return Unknown("無法確認排除設定，未量測。");
            if(budget.IsCancellationRequested) return Unknown("本次量測已達時間上限，可重新掃描。");
            try
            {
                if(!item.CanSelect || source.Errors!=0 || source.AppxError!=null || !source.Current(item))
                    return Unknown("無法完整核實安裝資訊，未量測。");
                bool eligible=item.Type switch
                {
                    "AppX"=>RemovalPackages.Valid(item),
                    "EXE" or "MSI"=>RemovalFolder.Allowed(item),
                    _=>false
                };
                if(!eligible || !RemovalFolder.Exclusive(source,item.Path,item))
                    return Unknown("無法確認獨立的安裝位置，未量測。");
                if(new ExtendedOptions{Excluded=excluded}.Overlaps(item.Path))
                    return Unknown("安裝位置涉及排除或禁讀範圍，未量測。");
                var amount=(measure ?? InstallFootprint.Measure)(item,excluded,budget.Token);
                budget.Token.ThrowIfCancellationRequested();
                if(amount is not >=0) return Unknown("無法完整讀取安裝目錄，可能受權限、保護規則或項目上限限制。");
                return item with {SizeBytes=amount,Measured=true,SizeNote="目錄量測，只計安裝目錄內的檔案長度。"};
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && budget.IsCancellationRequested)
            {
                return Unknown("本次量測已達時間上限，可重新掃描。");
            }
            catch(Exception ex) when(ExtendedRules.ReadFailure(ex) || ex is OverflowException)
            {
                return Unknown("安裝目錄無法存取或已變動，請重新掃描。");
            }
        }
    }
}
