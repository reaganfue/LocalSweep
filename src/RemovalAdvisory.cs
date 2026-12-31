using System.Text.RegularExpressions;

namespace LocalSweep;

internal static class RemovalAdvisory
{
    private static readonly HashSet<string> ChargingPackages=new(StringComparer.OrdinalIgnoreCase)
    {
        "E046963F.LenovoCompanion","LenovoCompanyLimited.LenovoVantageService",
        "B9ECED6F.ASUSPCAssistant","Microsoft.SurfaceHub"
    };

    internal static string Note(RemovalItem item)
    {
        int end=item.Id.IndexOf('_');
        bool applies=item.Type switch
        {
            "AppX"=>end>0 && ChargingPackages.Contains(item.Id[..end]),
            "EXE" or "MSI"=>item.Name.Equals("Lenovo Vantage Service",StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(item.Publisher,@"^Lenovo(?:\s|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant),
            _=>false
        };
        return applies ? "解除安裝後可能保留電池充電上限。請先在原廠程式中確認設定。" : "";
    }

    // A catalog snapshot identifies only a possible location. Capture and Safe
    // still require fresh evidence before and after removal.
    internal static string Preview(RemovalCatalog catalog,RemovalItem item) =>
        (item.Type is "EXE" or "MSI") && catalog.Current(item) && RemovalFolder.Allowed(item) &&
        RemovalFolder.Exclusive(catalog,item.Path,item) ?
            $"可能殘留的位置（依清單推估，移除後需另行核對）\n{item.Path}" : "沒有可預覽的獨立位置。";
}
