using v2rayN.Manager;
using v2rayN.Views;

namespace v2rayN;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App
{
    public static EventWaitHandle ProgramStarted;

    public App()
    {
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    /// <summary>
    /// Open only one process
    /// </summary>
    /// <param name="e"></param>
    protected override void OnStartup(StartupEventArgs e)
    {
        if (TryHandleInstallArgs(e.Args))
        {
            Environment.Exit(0);
            return;
        }

        var exePathKey = Utils.GetMd5(Utils.GetExePath());

        var rebootas = e.Args.Any(t => t == Global.RebootAs);
        ProgramStarted = new EventWaitHandle(false, EventResetMode.AutoReset, exePathKey, out var bCreatedNew);
        if (!rebootas && !bCreatedNew)
        {
            ProgramStarted.Set();
            Environment.Exit(0);
            return;
        }

        if (ProgramFilesInstall.ShouldElevateBeforeInit(Utils.GetBaseDirectory(), Utils.IsAdministrator()))
        {
            ProcUtils.RebootAsAdmin(true);
            Environment.Exit(0);
            return;
        }

        var startDisconnected = e.Args.Contains("--start-disconnected", StringComparer.OrdinalIgnoreCase);
        if (!AppManager.Instance.InitApp(startDisconnected))
        {
            UI.Show($"Loading GUI configuration file is abnormal,please restart the application{Environment.NewLine}加载GUI配置文件异常,请重启应用");
            Environment.Exit(0);
            return;
        }

        AppManager.Instance.WindowDialog = new WindowDialog();

        AppManager.Instance.InitComponents();

        RxAppBuilder.CreateReactiveUIBuilder()
            .WithWpf()
            .BuildApp();

        base.OnStartup(e);

        var mainWindowViewModel = new MainWindowViewModel();
        var viewFor = SimpleViewLocator.Instance.ResolveView(mainWindowViewModel);
        viewFor!.ViewModel = mainWindowViewModel;

        var mainWindow = (MainWindow)viewFor;
        mainWindow.Show();
        MainWindow = mainWindow;
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logging.SaveLog("App_DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject != null)
        {
            Logging.SaveLog("CurrentDomain_UnhandledException", (Exception)e.ExceptionObject);
        }
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logging.SaveLog("TaskScheduler_UnobservedTaskException", e.Exception);
    }

    private static bool TryHandleInstallArgs(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        var installIdx = Array.FindIndex(args, a => a.Equals(ProgramFilesInstall.InstallArg, StringComparison.OrdinalIgnoreCase));
        if (installIdx >= 0)
        {
            var sourceDir = installIdx + 1 < args.Length && !args[installIdx + 1].StartsWith('-')
                ? Path.GetFullPath(args[installIdx + 1])
                : Utils.GetBaseDirectory();
            if (!Utils.IsAdministrator())
            {
                ProgramFilesInstall.LaunchElevatedInstall(sourceDir);
                return true;
            }
            var (ok, msg) = ProgramFilesInstall.InstallElevated(sourceDir);
            if (ok)
            {
                MessageBox.Show(string.Format(ServiceLib.Resx.AppText.InstallPfDone, msg), "Detour", MessageBoxButton.OK, MessageBoxImage.Information);
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(msg, $"{Global.AppName}.exe"),
                        WorkingDirectory = msg,
                        UseShellExecute = true,
                    });
                }
                catch
                {
                    // user can launch from Start Menu
                }
            }
            else
            {
                MessageBox.Show(string.Format(ServiceLib.Resx.AppText.InstallPfFailed, msg), "Detour", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return true;
        }

        if (args.Any(a => a.Equals(ProgramFilesInstall.UninstallArg, StringComparison.OrdinalIgnoreCase)))
        {
            if (!Utils.IsAdministrator())
            {
                ProgramFilesInstall.LaunchElevatedUninstall(Utils.GetExePath());
                return true;
            }
            var confirm = MessageBox.Show(
                string.Format(ServiceLib.Resx.AppText.UninstallPfConfirm, ProgramFilesInstall.DefaultInstallDir),
                "Detour", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                return true;
            }
            var (ok, msg) = ProgramFilesInstall.UninstallElevated(ProgramFilesInstall.DefaultInstallDir);
            MessageBox.Show(
                string.Format(ok ? ServiceLib.Resx.AppText.UninstallPfDone : ServiceLib.Resx.AppText.UninstallPfFailed, msg),
                "Detour", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
            return true;
        }

        return false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Logging.SaveLog("OnExit");
        base.OnExit(e);
        Process.GetCurrentProcess().Kill();
    }
}
