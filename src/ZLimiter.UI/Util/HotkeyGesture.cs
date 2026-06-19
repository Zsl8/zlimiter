using System.Windows.Input;

namespace ZLimiter.UI.Util;

/// <summary>Formats, parses, and converts hotkey gestures to Win32 RegisterHotKey values.</summary>
public static class HotkeyGesture
{
    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    public static bool TryParse(string gesture, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(gesture)) return false;

        foreach (var raw in gesture.Split('+'))
        {
            string t = raw.Trim();
            switch (t.ToLowerInvariant())
            {
                case "ctrl":
                case "control": mods |= ModifierKeys.Control; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "win":
                case "windows": mods |= ModifierKeys.Windows; break;
                default:
                    string keyToken = t.Length == 1 && char.IsDigit(t[0]) ? "D" + t : t;
                    if (!Enum.TryParse(keyToken, true, out Key parsed)) return false;
                    key = parsed;
                    break;
            }
        }
        return key != Key.None;
    }

    /// <summary>Win32 modifier flags (ALT=1, CONTROL=2, SHIFT=4, WIN=8) and the virtual key.</summary>
    public static (uint Mods, uint Vk) ToWin32(ModifierKeys mods, Key key)
    {
        uint m = 0;
        if (mods.HasFlag(ModifierKeys.Alt)) m |= 1;
        if (mods.HasFlag(ModifierKeys.Control)) m |= 2;
        if (mods.HasFlag(ModifierKeys.Shift)) m |= 4;
        if (mods.HasFlag(ModifierKeys.Windows)) m |= 8;
        return (m, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    private static string KeyName(Key key)
    {
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (key - Key.NumPad0);
        return key.ToString();
    }
}
