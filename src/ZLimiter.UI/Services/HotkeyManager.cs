using System.Runtime.InteropServices;
using System.Windows.Interop;
using ZLimiter.Core.Models;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.Services;

/// <summary>
/// Registers global hotkeys with Win32 RegisterHotKey and dispatches them to actions.
/// Because registration is against the window handle, the hotkeys keep working while the
/// app is hidden in the tray. RegisterHotKey returning false (combo owned by another app)
/// is surfaced as a conflict.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly HwndSource _source;
    private readonly Action<HotkeyAction> _dispatch;
    private readonly Dictionary<int, HotkeyAction> _idToAction = new();
    private int _nextId = 0x9100;

    public List<string> LastConflicts { get; } = new();

    public HotkeyManager(HwndSource source, Action<HotkeyAction> dispatch)
    {
        _source = source;
        _dispatch = dispatch;
        _source.AddHook(WndProc);
    }

    /// <summary>Re-registers all hotkeys from the saved gesture map.</summary>
    public void Reload(Dictionary<string, string> gestures)
    {
        UnregisterAll();
        LastConflicts.Clear();
        if (gestures is null) return;

        foreach (var kv in gestures)
        {
            if (!Enum.TryParse(kv.Key, out HotkeyAction action)) continue;
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            if (!HotkeyGesture.TryParse(kv.Value, out var mods, out var key)) continue;

            var (m, vk) = HotkeyGesture.ToWin32(mods, key);
            int id = _nextId++;
            if (RegisterHotKey(_source.Handle, id, m, vk))
                _idToAction[id] = action;
            else
                LastConflicts.Add($"{action}: '{kv.Value}' is already used by another app.");
        }
    }

    private void UnregisterAll()
    {
        foreach (var id in _idToAction.Keys)
            UnregisterHotKey(_source.Handle, id);
        _idToAction.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _idToAction.TryGetValue(wParam.ToInt32(), out var action))
        {
            _dispatch(action);
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        try { _source.RemoveHook(WndProc); } catch { /* ignore */ }
    }
}
