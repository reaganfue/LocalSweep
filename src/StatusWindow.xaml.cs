using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LocalSweep;

public partial class StatusWindow : Window
{
    private CancellationTokenSource? sampling;
    private readonly Func<CancellationToken,CpuWatch?,Task<StatusSnapshot>> sample;
    private readonly Func<bool,string?> pickPath;
    private StatusSnapshot? displayed;
    private readonly DispatcherTimer freshness=new(){Interval=TimeSpan.FromSeconds(1)};
    private FileStream? recording;
    private long rows;
    private long generation;
    internal Invocation Settings { get; private set; }=CommandRouter.Parse(["status","--watch"]);

    public StatusWindow() : this(StatusSampler.Sample) { }

    internal StatusWindow(Func<CancellationToken,Task<StatusSnapshot>> sample)
        : this((token,_)=>sample(token)) { }

    internal StatusWindow(Func<CancellationToken,CpuWatch?,Task<StatusSnapshot>> sample,Func<bool,string?>? pickPath=null)
    {
        this.sample=sample;
        this.pickPath=pickPath ?? PickPath;
        InitializeComponent();
        DescribeSettings();
        Viewport.Fit(this);
        freshness.Tick+=(_,_)=>UpdateFreshness();
        Loaded+=(_,_)=>Start();
        Closed+=(_,_)=>{ Stop(); EndRecording(); };
    }

    private void DescribeSettings()
    {
        static string Duration(TimeSpan value) =>
            value.TotalHours>=1 && value.TotalHours%1==0 ? $"{value.TotalHours} 小時" :
            value.TotalMinutes>=1 && value.TotalMinutes%1==0 ? $"{value.TotalMinutes} 分鐘" :
            value.TotalSeconds>=1 ? $"{value.TotalSeconds} 秒" : $"{value.TotalMilliseconds} 毫秒";
        ActiveSettings.Text=$"每 {Duration(Settings.Interval)} 取樣 · "+(Settings.Alerts
            ? $"CPU 超過 {Settings.Threshold}% 持續 {Duration(Settings.Window)} 時警示" : "CPU 警示已關閉");
    }

    private void ApplyClick(object sender,RoutedEventArgs e)
    {
        try
        {
            Settings=CommandRouter.Parse(["status","--watch","--interval",SampleInterval.Text,
                "--proc-cpu-threshold",CpuThreshold.Text,"--proc-cpu-window",CpuWindow.Text,
                CpuAlerts.IsChecked==true ? "--proc-cpu-alerts=true" : "--proc-cpu-alerts=false"]);
        }
        catch (ArgumentException)
        {
            SettingsMessage.Text="未套用。請確認兩個期間皆為 1ms 至 24h，CPU 門檻請填非負數字，小數點用「.」。";
            return;
        }
        DescribeSettings();
        SettingsMessage.Text=sampling==null ? "已套用。下次取樣時生效。" : "已套用，重新計算 CPU 警示時間。";
        if (sampling!=null) Start();
    }

    private void Stop()
    {
        generation++;
        sampling?.Cancel();
        sampling=null;
        UpdateFreshness();
    }

    private void UpdateFreshness()
    {
        // Check while the next sample is pending. Each sample already waits at least 500 ms.
        freshness.IsEnabled=sampling!=null && displayed!=null;
        if(freshness.IsEnabled && displayed is { } snapshot && snapshot.CollectedAt!=default)
        {
            var age=DateTimeOffset.Now-snapshot.CollectedAt;
            if(age.TotalSeconds>=Math.Max(1,2*Settings.Interval.TotalSeconds))
            {
                StaleNotice.Text=$"資料可能已過期 · 已 {(long)age.TotalSeconds:N0} 秒未更新";
                StaleNotice.Visibility=Visibility.Visible;
                return;
            }
        }
        StaleNotice.Visibility=Visibility.Collapsed;
    }

    private async void Start()
    {
        Stop();
        long current=++generation;
        using var lifetime=new CancellationTokenSource();
        sampling=lifetime;
        var token=lifetime.Token;
        var watch=Settings.Alerts ? new CpuWatch(Settings.Threshold,Settings.Window) : null;
        Pause.Content="暫停";
        Timestamp.Text=displayed==null ? "正在取樣…" : $"正在取樣 · 上次更新於 {displayed.CollectedAt:HH:mm:ss}";
        UpdateFreshness();
        UpdateRecording();
        try
        {
            while (!token.IsCancellationRequested)
            {
                long tick=Stopwatch.GetTimestamp();
                var data=await sample(token,watch);
                if (generation!=current || token.IsCancellationRequested) return;
                Render(data);
                if (recording!=null) Append(data);
                var delay=Settings.Interval-Stopwatch.GetElapsedTime(tick);
                await Task.Delay(delay.TotalMilliseconds>=1 ? delay : TimeSpan.FromMilliseconds(1),token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation!=current) return;
            EndRecording();
            displayed=null;
            SaveSnapshot.IsEnabled=RecordStream.IsEnabled=false;
            SaveSnapshot.ToolTip=RecordStream.ToolTip="請重新取樣後再另存。";
            Cards.Visibility=Visibility.Hidden;
            Timestamp.Text="取樣中斷，請重新取樣";
            Notice.Text=$"無法讀取即時資料（{ex.GetType().Name}）";
            Pause.Content="重新取樣";
        }
        finally { if (generation==current) { sampling=null; UpdateFreshness(); } }
    }

    private void PauseClick(object sender,RoutedEventArgs e)
    {
        if (sampling==null) { Start(); return; }
        Stop();
        Pause.Content="繼續";
        Timestamp.Text=displayed==null ? "已暫停 · 尚無快照" : $"已暫停 · 快照時間 {displayed.CollectedAt:HH:mm:ss}";
        UpdateRecording();
    }
    private void CloseClick(object sender,RoutedEventArgs e) => Close();

    private string? PickPath(bool stream)
    {
        string extension=stream ? "ndjson" : "json";
        var picker=new SaveFileDialog
        {
            Title=stream ? "錄製監控資料至新檔案" : "另存目前快照至新檔案",
            Filter=$"{extension.ToUpperInvariant()}|*.{extension}",DefaultExt="."+extension,
            FileName=$"LocalSweep-status-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}",
            OverwritePrompt=false
        };
        return picker.ShowDialog(this)==true ? picker.FileName : null;
    }

    private void SaveClick(object sender,RoutedEventArgs e)
    {
        // Keep the sample the user clicked, even while the file dialog pumps new updates.
        if (displayed is not { } snapshot) return;
        SaveStatus.ToolTip=null;
        try
        {
            var path=pickPath(false);
            if (path==null) { SaveStatus.Text="已取消另存。"; return; }
            LocalArchive.Export(path,CommandRouter.Envelope("status",snapshot));
            SaveStatus.Text=$"已另存 {snapshot.CollectedAt:HH:mm:ss} 的快照至 {Path.GetFileName(path)}";
            SaveStatus.ToolTip=path;
        }
        catch (Exception ex) { SaveStatus.Text="另存失敗，請選用新的本機 .json 檔名。"+ex.Message; }
    }

    private void RecordClick(object sender,RoutedEventArgs e)
    {
        if (recording!=null) { EndRecording(); return; }
        if (displayed==null || sampling==null) return;
        try
        {
            var path=pickPath(true);
            if (path==null) { StreamStatus.Text="已取消錄製。"; return; }
            if (displayed==null || sampling==null || !IsVisible) { StreamStatus.Text="未錄製，請重新取樣。"; return; }
            recording=LocalArchive.OpenNew(path,ndjson:true);
            rows=0;
            RecordStream.Content="停止錄製";
            RecordStream.ToolTip="停止並關閉目前的 NDJSON 檔案。";
            Append(displayed);
        }
        catch (Exception ex) { StreamStatus.Text="無法開始錄製，請選用新的本機 .ndjson 檔名。"+ex.Message; }
    }

    private void Append(StatusSnapshot data)
    {
        if (recording==null) return;
        try
        {
            var line=JsonSerializer.SerializeToUtf8Bytes(CommandRouter.Envelope("status",data));
            recording.Write(line);
            recording.WriteByte((byte)'\n');
            recording.Flush();
            rows++;
            UpdateRecording();
        }
        catch (Exception ex) { EndRecording(ex); }
    }

    private void EndRecording(Exception? error=null)
    {
        if (recording==null) return;
        var output=recording;
        recording=null;
        try { output.Dispose(); }
        catch (Exception ex) { error??=ex; }
        RecordStream.Content="錄製 NDJSON";
        UpdateRecording();
        StreamStatus.Text=error==null ? $"已停止錄製 · 共 {rows:N0} 筆 · {output.Name}" :
            $"錄製中斷，檔案可能不完整。請檢查 {output.Name}。{error.Message}";
    }

    private void UpdateRecording()
    {
        if (recording!=null)
        {
            string state=sampling==null ? "錄製已暫停" : "錄製中";
            StreamStatus.Text=$"{state} · 已寫入 {rows:N0} 筆 · {Path.GetFileName(recording.Name)}";
            return;
        }
        if (displayed==null) return;
        RecordStream.IsEnabled=sampling!=null;
        RecordStream.ToolTip=sampling==null ? "請先繼續取樣，再開始錄製。" :
            "從目前快照開始，每次取樣新增一行。暫停時不寫入，關閉視窗會停止錄製。";
    }

    private static string Percent(double? value) => value.HasValue ? $"{value:N1}%" : "—";
    private static string Size(long? bytes) => bytes.HasValue ? $"{bytes/1073741824d:N1} GiB" : "—";
    private static string Rate(double? value) => value switch
    {
        null=>"—",>=1048576=>$"{value/1048576:N1} MiB/s",>=1024=>$"{value/1024:N1} KiB/s",_=>$"{value:N0} B/s"
    };
    private static void Meter(ProgressBar bar,double? value)
    {
        bar.Visibility=value.HasValue ? Visibility.Visible : Visibility.Hidden;
        if (value.HasValue) bar.Value=value.Value;
    }
    private void Render(StatusSnapshot data)
    {
        displayed=data;
        SaveSnapshot.IsEnabled=true;
        SaveSnapshot.ToolTip="將畫面上的快照另存為新的 JSON 檔案，包含程序與網路介面名稱。";
        if (recording==null) UpdateRecording();
        Cards.Visibility=Visibility.Visible;
        Timestamp.Text=$"更新於 {data.CollectedAt:HH:mm:ss} · — 表示資料不足";
        UpdateFreshness();
        Health.Text=data.HealthScore.HasValue ? $"{data.HealthScore} / 100" : "未評分";
        Basis.Text=data.HealthBasis;
        var up=TimeSpan.FromSeconds(data.UptimeSeconds);
        SystemInfo.Text=$"{data.Platform} · 已開機 {up.Days} 天 {up.Hours} 小時 {up.Minutes} 分";
        Cpu.Text=$"CPU   {Percent(data.CpuPercent)}";
        Meter(CpuBar,data.CpuPercent);
        Cores.Text=string.Join("    ",data.LogicalCpuPercent.Select((v,i)=>$"#{i}  {Percent(v)}"));
        Memory.Text=$"記憶體   {Percent(data.MemoryPercent)}";
        Meter(MemoryBar,data.MemoryPercent);
        MemoryLeader.Text=data.TopMemoryProcess is { } top
            ? $"總工作集最大 · {top.Name}（PID {top.Id}） {top.WorkingSetBytes/1048576d:N1} MiB"
            : "總工作集最大 · 無可用資料";
        MemoryAlert.Text="記憶體用量偏高，已超過 88%。";
        MemoryAlert.Visibility=data.MemoryDiagnosis==null ? Visibility.Collapsed : Visibility.Visible;
        Available.Text=$"可用 {Size(data.AvailableMemoryBytes)}  /  共 {Size(data.TotalMemoryBytes)}";
        Activity.Text=$"讀取 {Rate(data.ReadBytesPerSecond)}    寫入 {Rate(data.WriteBytesPerSecond)}";
        Volumes.Text=data.Drives.Count==0 ? "無可用資料" : string.Join("\n",data.Drives.Select(d=>
            $"{d.Root}  {d.Format}    已用 {Percent(d.UsedPercent)}\n可用 {Size(d.FreeBytes)}  /  共 {Size(d.TotalBytes)}"));
        var power=data.Power;
        Power.Text=(power.Online switch { true=>"外接電源",false=>"電池供電",_=>"來源不明" })+
            (power.Battery switch { false=>" · 無電池",null=>" · 電池不明",_=>" · "+Percent(power.Percent) })+
            (power.Charging==true ? " · 充電中" : power.SecondsLeft!=null ? $" · 約剩 {power.SecondsLeft/60} 分" : "");
        Network.Text=data.Network.Count==0 ? "無可用資料" : string.Join("\n",data.Network.Select(n=>
            $"{n.Name}    ↓ {Rate(n.ReceiveBytesPerSecond)}    ↑ {Rate(n.SendBytesPerSecond)}"));
        Processes.Text=data.ProcessCount.HasValue ? $"程序 · 共 {data.ProcessCount} 個" : "程序 · 無可用資料";
        TopProcesses.ItemsSource=data.Processes.Select(p=>new
        {
            p.Name, Pid=$"PID {p.Id}", Load="CPU  "+Percent(p.CpuPercent), Size=$"{p.WorkingSetBytes/1048576d:N1} MiB"
        }).ToArray();
        Notice.Text=string.Join(" · ",data.Warnings);
    }
}
