using System.Windows;
namespace LocalSweep;
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [MaintenanceElevation.Switch or SystemCleanupElevation.Switch,..])
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            try
            {
                Shutdown(e.Args[0]==SystemCleanupElevation.Switch ?
                    await SystemCleanupElevation.RunOnceAsync(e.Args) : await MaintenanceElevation.RunOnceAsync(e.Args));
            }
            catch (Exception) { Shutdown(2); }
            return;
        }
        Invocation? request=null;
        if(e.Args.Length>0)
        {
            try { request=CommandRouter.Parse(e.Args); }
            catch(ArgumentException) { }
            if(request?.Gui!=true)
            {
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try { Shutdown(await CommandRouter.Run(e.Args)); }
                catch { Shutdown(2); }
                return;
            }
        }
        var main=new MainWindow();
        MainWindow=main;
        main.Show();
        if(request!=null) _=main.Dispatcher.InvokeAsync(()=>main.OpenCommand(request.Command,request.Path));
    }
}
