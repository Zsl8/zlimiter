using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.Controls;

/// <summary>A read-only text box that captures a key combination into <see cref="Gesture"/>.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty GestureProperty = DependencyProperty.Register(
        nameof(Gesture), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnGestureChanged));

    public string Gesture
    {
        get => (string)GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = Cursors.Hand;
        ToolTip = "Click and press a shortcut. Esc or Backspace clears it.";
        UpdateText();
    }

    private static void OnGestureChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox b) b.UpdateText();
    }

    private void UpdateText() => Text = string.IsNullOrEmpty(Gesture) ? "Not set" : Gesture;

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        Text = "Press a shortcut...";
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        UpdateText();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        if (key is Key.Escape or Key.Back or Key.Delete)
        {
            Gesture = string.Empty;
            return;
        }

        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None) return; // a global hotkey needs at least one modifier
        Gesture = HotkeyGesture.Format(mods, key);
    }
}
