using System.Windows;
using System.Windows.Threading;
using TJModManager.App.Services;
using TJModManager.App.ViewModels;
using TJModManager.Core;
using TJModManager.Core.Catalog;
using TJModManager.Core.Net;
using TJModManager.Core.State;

namespace TJModManager.App;

/// <summary>
/// Composition root: builds the service graph, applies the saved theme
/// before the window shows, and routes unhandled exceptions to the error
/// log + a themed dialog (never a raw crash box).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new AppPaths();
        paths.EnsureCreated();
        ErrorLog.Initialize(paths);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ErrorLog.Log("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Log("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        CleanupOldExe();

        var downloader = new Downloader();
        var service = new ModManagerService(
            paths,
            new WindowsDetectionEnvironment(),
            new BlSdkCatalogSource(downloader, paths),
            downloader);

        ThemeManager.ApplyTheme(service.State.Settings.ThemeId, service.State.Settings);

        var shell = new ShellViewModel(service);
        var window = new MainWindow { DataContext = shell };
        if (service.State.Settings.AutoMaximize)
            window.WindowState = WindowState.Maximized;
        MainWindow = window;
        window.Show();

        _ = shell.InitializeAsync();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Log("UI exception", e.Exception);
        e.Handled = true;
        try
        {
            Views.ConfirmDialog.Show(
                title: "Something went wrong",
                body: $"{ErrorLog.Innermost(e.Exception).Message}\n\nThe details were written to the error log (Updates tab). The app is still running — if it keeps happening, restart it and check the log.",
                confirmText: "OK",
                cancelText: null);
        }
        catch
        {
            // If even the dialog fails, the log entry above is the record.
        }
    }

    /// <summary>Removes the previous exe left behind by a self-update.</summary>
    private static void CleanupOldExe()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            var old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            var pending = exe + ".new";
            if (File.Exists(pending)) File.Delete(pending);
        }
        catch
        {
            // A locked leftover is harmless; next start tries again.
        }
    }
}
