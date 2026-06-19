using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ZLimiter.UI.Services;

/// <summary>
/// Kind drives the toast's accent colour / icon in the view.
/// </summary>
public enum ToastKind { Success, Info, Error }

/// <summary>
/// A single transient notification. <see cref="Kind"/> is exposed as a lowercase
/// string so the XAML template can switch colours with simple DataTriggers.
/// </summary>
public sealed class ToastItem : ObservableObject
{
    public ToastItem(string message, ToastKind kind)
    {
        Message = message;
        Kind = kind;
    }

    public string Message { get; }
    public ToastKind Kind { get; }

    /// <summary>"success" | "info" | "error" - used by template DataTriggers.</summary>
    public string KindText => Kind switch
    {
        ToastKind.Error => "error",
        ToastKind.Info => "info",
        _ => "success",
    };
}

/// <summary>
/// Pure-UI notification host. Holds the visible toasts and auto-dismisses each one
/// after a short delay. Lives on the MainViewModel and is bound by an overlay in
/// MainWindow; it never touches the engine, IPC, rules or settings.
/// </summary>
public sealed class ToastService : ObservableObject
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(3.4);

    public ObservableCollection<ToastItem> Items { get; } = new();

    public void Success(string message) => Show(message, ToastKind.Success);
    public void Info(string message) => Show(message, ToastKind.Info);
    public void Error(string message) => Show(message, ToastKind.Error);

    public void Show(string message, ToastKind kind = ToastKind.Success)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var item = new ToastItem(message, kind);
        Items.Insert(0, item);

        // Cap the stack so a burst of actions can't pile up forever.
        while (Items.Count > 4) Items.RemoveAt(Items.Count - 1);

        var timer = new DispatcherTimer { Interval = Lifetime };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Items.Remove(item);
        };
        timer.Start();
    }
}
