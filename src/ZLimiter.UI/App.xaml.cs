using System.Threading;
using System.Windows;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Views;

namespace ZLimiter.UI;

public partial class App : Application
{
    // Single-instance guard so we don't run two UIs against one engine.
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(initiallyOwned: true, "ZLimiter.UI.SingleInstance", out bool isNew);
        if (!isNew)
        {
            // Another instance already owns the UI; just exit quietly.
            Shutdown();
            return;
        }

        // Apply the persisted theme as early as possible to avoid a flash.
        var settings = new RuleStore().LoadSettings();
        ThemeManager.Apply(settings.Theme);

        // Keep running when the window is hidden to the tray.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var window = new MainWindow();
        bool startHidden = settings.StartMinimized || e.Args.Contains("--tray");

        window.Show();
        if (startHidden && settings.MinimizeToTray)
            window.HideToTray();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
