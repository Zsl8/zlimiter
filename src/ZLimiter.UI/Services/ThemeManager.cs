using System.Windows;
using ZLimiter.Core.Models;

namespace ZLimiter.UI.Services;

/// <summary>
/// Hot-swaps the active theme dictionary (slot 0 in App.xaml's merged dictionaries).
/// All control styles use DynamicResource, so swapping updates the whole UI live.
/// </summary>
public static class ThemeManager
{
    public static void Apply(AppTheme theme)
    {
        string source = theme == AppTheme.Light ? "Themes/Light.xaml" : "Themes/Dark.xaml";
        var dict = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };

        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0)
            merged[0] = dict;        // replace the theme slot
        else
            merged.Insert(0, dict);
    }
}
