using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace LocalSweep;

public partial class StatusWindow : Window
{
    private CancellationTokenSource? sampling;
    private readonly Func<CancellationToken,Task<StatusSnapshot>> sample;
    private long generation;

    public StatusWindow() : this(StatusSampler.SnapshotAsync) { live=true; }
    private readonly bool live;

    internal StatusWindow(Func<CancellationToken,Task<StatusSnapshot>> sample)
    {
        this.sample=sample;
        InitializeComponent();
        Viewport.Fit(this);
        Loaded+=(_,_)=>Start();
        Closed+=(_,_)=>Stop();
    }

    private void Stop()
    {
        generation++;
        sampling?.Cancel();
        sampling=null;
    }

    private async void Start()
    {
        Stop();
        long current=++generation;
        using var lifetime=new CancellationTokenSource();
        sampling=lifetime;
        var token=lifetime.Token;
        var watch=new CpuWatch(100,TimeSpan.FromMinutes(5));
        Pause.Content="暫停";
        Timestamp.Text="正在取樣…";
        try
        {
            while (!token.IsCancellationRequested)
            {
                long tick=Stopwatch.GetTimestamp();
                var data=live ? await StatusSampler.Sample(token,watch) : await sample(token);
                if (generation!=current || token.IsCancellationRequested) return;
                Render(data);
                var delay=TimeSpan.FromSeconds(1)-Stopwatch.GetElapsedTime(tick);
                await Task.Delay(delay>TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(50),token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation!=current) return;
            Cards.Visibility=Visibility.Hidden;
            Timestamp.Text="取樣中斷，請重新取樣";
            Notice.Text=$"無法讀取即時資料（{ex.GetType().Name}）";
            Pause.Content="重新取樣";
        }
        finally { if (generation==current) sampling=null; }
    }

    private void PauseClick(object sender,RoutedEventArgs e)
    {
        if (sampling==null) { Start(); return; }
        Stop();
        Pause.Content="繼續";
        Timestamp.Text="已暫停 · "+Timestamp.Text;
    }
    private void CloseClick(object sender,RoutedEventArgs e) => Close();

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
        Cards.Visibility=Visibility.Visible;
        Timestamp.Text=$"更新於 {data.CollectedAt:HH:mm:ss} · 約每秒取樣 · — 表示資料不足";
        Health.Text=data.HealthScore.HasValue ? $"{data.HealthScore} / 100" : "未評分";
        Basis.Text=data.HealthBasis;
        var up=TimeSpan.FromSeconds(data.UptimeSeconds);
        SystemInfo.Text=$"{data.Platform} · 已開機 {up.Days} 天 {up.Hours} 小時 {up.Minutes} 分";
        Cpu.Text=$"CPU   {Percent(data.CpuPercent)}";
        Meter(CpuBar,data.CpuPercent);
        Cores.Text=string.Join("    ",data.LogicalCpuPercent.Select((v,i)=>$"#{i}  {Percent(v)}"));
        Memory.Text=$"記憶體   {Percent(data.MemoryPercent)}";
        Meter(MemoryBar,data.MemoryPercent);
        MemoryAlert.Text=data.MemoryDiagnosis ?? "";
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
