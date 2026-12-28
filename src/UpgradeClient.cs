using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal sealed record UpgradeOffer(Version Version,string Link,string Sha256,long Size);
internal static class UpgradeClient
{
    internal const string Repository="reaganfue/LocalSweep";
    internal const string Product="{3255D127-6CDC-4BE4-A182-5A5614F5D44D}";
    internal static readonly Version Current=new(typeof(App).Assembly.GetName().Version!.ToString(3));
    private static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false})
        { Timeout=TimeSpan.FromMinutes(5),DefaultRequestHeaders={ { "User-Agent","LocalSweep/"+Current } } };

    internal static UpgradeOffer? Parse(JsonElement release)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string tag=release.GetProperty("tag_name").GetString() ?? "";
        if(!Regex.IsMatch(tag,@"\Av[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}\z") ||
            !Version.TryParse(tag[1..],out var version) || tag!="v"+version || version<=Current) return null;
        string file=$"LocalSweep-{version}-win-x64.msi";
        var asset=release.GetProperty("assets").EnumerateArray().Single(x=>x.GetProperty("name").GetString()==file);
        string link=$"https://github.com/{Repository}/releases/download/{tag}/{file}";
        string hash=asset.GetProperty("digest").GetString() ?? "";
        long size=asset.GetProperty("size").GetInt64();
        if (asset.GetProperty("browser_download_url").GetString()!=link ||
            asset.GetProperty("state").GetString()!="uploaded" || !Regex.IsMatch(hash,@"\Asha256:[a-f0-9]{64}\z") ||
            size is <=0 or >268435456) throw new InvalidDataException("版本來源或摘要無法核對。");
        return new(version,link,hash[7..].ToUpperInvariant(),size);
    }
    internal static async Task<UpgradeOffer?> CheckAsync(CancellationToken token)
    {
        using var response=await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest",
            HttpCompletionOption.ResponseHeadersRead,token);
        if(response.StatusCode==HttpStatusCode.NotFound) throw new IOException("找不到公開正式版，或無法存取版本庫。");
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2*1024*1024,token);
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        return Parse(json.RootElement);
    }

    internal static bool Matches(string file,UpgradeOffer offer)
    {
        using var input=File.OpenRead(file);
        return offer.Version>Current && input.Length==offer.Size &&
            Convert.ToHexString(SHA256.HashData(input))==offer.Sha256 && InstallerEvidence.Database(file,offer.Version);
    }

    internal static async Task<string> DownloadAsync(UpgradeOffer offer,CancellationToken token)
    {
        if (await CheckAsync(token)!=offer) throw new IOException("版本已變動，請重新查詢。");
        using var first=await Client.GetAsync(offer.Link,HttpCompletionOption.ResponseHeadersRead,token);
        Uri? location=first.Headers.Location;
        if (first.StatusCode!=HttpStatusCode.Found ||
            location is not {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:"",Host:"release-assets.githubusercontent.com"})
            throw new IOException("下載位置無法確認。");
        using var result=await Client.GetAsync(location,HttpCompletionOption.ResponseHeadersRead,token);
        result.EnsureSuccessStatusCode();
        if(result.Content.Headers.ContentLength!=offer.Size) throw new IOException("下載長度不符。");
        string path=Path.Combine(Scanner.LocalDirectory(Path.TrimEndingDirectorySeparator(Path.GetTempPath())),
            $"LocalSweep-{offer.Version}-{Guid.NewGuid():N}.msi");
        await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            await using var input=await result.Content.ReadAsStreamAsync(token);
            await input.CopyToAsync(output,token);
        }
        if(!Matches(path,offer)) throw new IOException("套件雜湊或產品識別不符，停止更新。");
        return path;
    }

    internal static void Install(string path,UpgradeOffer offer,bool confirmed)
    {
        if(!confirmed) return;
        using var locked=File.OpenRead(path);
        if(!Matches(path,offer)) throw new IOException("安裝檔已變動。");
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=false};
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("/norestart");
        using var process=Process.Start(start) ?? throw new IOException("無法啟動 Windows Installer。");
    }

    internal static AppDispatch Remove(bool confirmed)
    {
        if(!confirmed) return AppDispatch.Cancelled;
        var services=AppsWindows.Services();
        var catalog=services.Read(default);
        var app=catalog.Items.SingleOrDefault(x=>x.Key.Equals(Product,StringComparison.OrdinalIgnoreCase));
        if(catalog.Errors!=0 || app==null || app.Name!="LocalSweep" || app.Version!=Current.ToString() ||
            !app.WindowsInstaller || !Path.GetFullPath(AppContext.BaseDirectory).Equals(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LocalSweep")+
                Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("未找到相符的安裝版。可攜版請關閉程式後自行管理解壓縮資料夾。");
        return services.Uninstall(catalog,app,true,default);
    }
}
