using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZLimiter.UI.Util;

/// <summary>
/// Extracts an application's icon from its executable path and returns a cached,
/// frozen WPF ImageSource. Every failure mode (no path, missing file, no icon,
/// access denied) falls back to a shared placeholder so the UI never throws.
/// </summary>
public static class ProcessIconExtractor
{
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ImageSource> Placeholder = new(CreatePlaceholder);

    public static ImageSource GetIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return Placeholder.Value;

        return Cache.GetOrAdd(executablePath, static path =>
        {
            try
            {
                if (!File.Exists(path))
                    return Placeholder.Value;

                using System.Drawing.Icon? icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is null)
                    return Placeholder.Value;

                var src = Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze(); // cross-thread safe + cached
                return src;
            }
            catch
            {
                // Missing icon, locked file, denied access — use the placeholder.
                return Placeholder.Value;
            }
        });
    }

    private static ImageSource CreatePlaceholder()
    {
        // A simple rounded gray square drawn once and frozen.
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var brush = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x4C));
            dc.DrawRoundedRectangle(brush, null, new Rect(0, 0, 32, 32), 7, 7);
            var dot = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB2));
            dc.DrawEllipse(dot, null, new Point(16, 16), 5, 5);
        }
        var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
