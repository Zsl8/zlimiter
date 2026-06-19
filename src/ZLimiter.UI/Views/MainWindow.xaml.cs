using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ZLimiter.UI.Services;
using ZLimiter.UI.ViewModels;

namespace ZLimiter.UI.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private HotkeyManager? _hotkeys;
    private bool _reallyExit;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TryEnableDarkTitleBar();
        SetTrayIcon();
        InitHotkeys();
        _vm.Start();
    }

    private void InitHotkeys()
    {
        try
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            if (source is null) return;
            _hotkeys = new HotkeyManager(source, a => Dispatcher.Invoke(() => _vm.ExecuteHotkey(a)));
            _vm.AttachHotkeys(_hotkeys);
            _vm.WindowToggleRequested += OnWindowToggleRequested;
        }
        catch { /* hotkeys are optional; never block startup */ }
    }

    private void OnWindowToggleRequested()
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
            ShowFromTray();
        else
            HideToTray();
    }

    private bool MinimizeToTray => _vm.Settings.Settings.MinimizeToTray;

    public void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
    }

    public void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;   // bring to front
        Topmost = false;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && MinimizeToTray)
            HideToTray();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Close button hides to tray unless the user explicitly chose Exit.
        if (_reallyExit || !MinimizeToTray)
        {
            _vm.Dispose();
            Tray.Dispose();
            Application.Current.Shutdown();
            return;
        }

        e.Cancel = true;
        HideToTray();
    }

    private void Tray_OnDoubleClick(object sender, RoutedEventArgs e) => ShowFromTray();
    private void TrayOpen_OnClick(object sender, RoutedEventArgs e) => ShowFromTray();

    private void TrayExit_OnClick(object sender, RoutedEventArgs e)
    {
        _reallyExit = true;
        Close();
    }

    private void SetTrayIcon()
    {
        string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "zlimiter.ico");
        try
        {
            if (System.IO.File.Exists(icoPath))
            {
                // Branded tray + window icon.
                Tray.Icon = new System.Drawing.Icon(icoPath);
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri(icoPath), System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
            else
            {
                Tray.Icon = System.Drawing.SystemIcons.Application;
            }
        }
        catch
        {
            // Fall back to a stock icon if the file is missing or unreadable.
            try { Tray.Icon = System.Drawing.SystemIcons.Application; } catch { /* ignore */ }
        }
    }

    // --- Dark immersive title bar (Win10 1809+) -------------------------------
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void TryEnableDarkTitleBar()
    {
        try
        {
            const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int useDark = _vm.Settings.Settings.Theme == Core.Models.AppTheme.Dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch
        {
            // Older Windows builds: title bar stays default; not fatal.
        }
    }
}
