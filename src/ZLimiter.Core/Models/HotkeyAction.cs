namespace ZLimiter.Core.Models;

/// <summary>Actions that can be bound to a global hotkey.</summary>
public enum HotkeyAction
{
    OpenClose,
    ShowHideTray,
    ToggleAllLimits,
    ToggleSelectedRule,
    BlockSelectedApp,
    AllowSelectedApp,
    PauseResumeMonitoring,
    QuickRulePopup
}
