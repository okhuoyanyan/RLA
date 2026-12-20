using System.Windows;
using System.Windows.Threading;
using EarLab.App.Services;

namespace EarLab.App;

public partial class App : Application
{
    public static EarLabSession Services { get; private set; } = null!;
    public static MainWindow? Shell { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--smoke", StringComparison.OrdinalIgnoreCase))
        {
            Diagnostics.SmokeRunner.Run(e.Args[1]);
            return;
        }
        Services = new EarLabSession();
        Shell = new MainWindow(Services);
        MainWindow = Shell;
        Shell.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RLA");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch { }
        Views.RlaDialog.ShowError(Current?.MainWindow, "RLA 错误", "发生未处理的界面错误：\n" + e.Exception.Message);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Services?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
