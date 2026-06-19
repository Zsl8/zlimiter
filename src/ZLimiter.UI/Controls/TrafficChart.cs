using System.Windows;
using System.Windows.Media;

namespace ZLimiter.UI.Controls;

/// <summary>
/// A dependency-free, theme-aware traffic chart. Draws download + upload as filled
/// lines over an auto-scaled area with a faint grid. Re-renders only when the data or
/// size changes, so live updates stay smooth and never block the UI thread.
/// </summary>
public sealed class TrafficChart : FrameworkElement
{
    public static readonly DependencyProperty DownValuesProperty = DependencyProperty.Register(
        nameof(DownValues), typeof(double[]), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpValuesProperty = DependencyProperty.Register(
        nameof(UpValues), typeof(double[]), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownBrushProperty = DependencyProperty.Register(
        nameof(DownBrush), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpBrushProperty = DependencyProperty.Register(
        nameof(UpBrush), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(Brushes.MediumSeaGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public double[]? DownValues { get => (double[]?)GetValue(DownValuesProperty); set => SetValue(DownValuesProperty, value); }
    public double[]? UpValues { get => (double[]?)GetValue(UpValuesProperty); set => SetValue(UpValuesProperty, value); }
    public Brush DownBrush { get => (Brush)GetValue(DownBrushProperty); set => SetValue(DownBrushProperty, value); }
    public Brush UpBrush { get => (Brush)GetValue(UpBrushProperty); set => SetValue(UpBrushProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 1 || h <= 1) return;

        var down = DownValues;
        var up = UpValues;

        // Auto scale to the largest value across both series (min floor avoids div/0).
        double max = 1;
        max = Math.Max(max, MaxOf(down));
        max = Math.Max(max, MaxOf(up));

        // Faint horizontal grid (4 bands).
        var gridPen = new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
        gridPen.Freeze();
        for (int i = 1; i < 4; i++)
        {
            double y = h * i / 4.0;
            dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        }

        DrawSeries(dc, up, UpBrush, w, h, max);
        DrawSeries(dc, down, DownBrush, w, h, max);
    }

    private static double MaxOf(double[]? v)
    {
        if (v is null || v.Length == 0) return 0;
        double m = 0;
        for (int i = 0; i < v.Length; i++) if (v[i] > m) m = v[i];
        return m;
    }

    private static void DrawSeries(DrawingContext dc, double[]? values, Brush brush, double w, double h, double max)
    {
        if (values is null || values.Length < 2) return;

        int n = values.Length;
        double headroom = h * 0.92;     // leave 8% at the top
        double bottom = h;

        Point P(int i) => new(
            n == 1 ? 0 : i * (w / (n - 1)),
            bottom - (values[i] / max) * headroom);

        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var lc = line.Open())
        {
            lc.BeginFigure(P(0), false, false);
            var pts = new List<Point>(n - 1);
            for (int i = 1; i < n; i++) pts.Add(P(i));
            lc.PolyLineTo(pts, true, false);
        }
        using (var fc = fill.Open())
        {
            fc.BeginFigure(new Point(0, bottom), true, true);
            var pts = new List<Point>(n + 1);
            for (int i = 0; i < n; i++) pts.Add(P(i));
            pts.Add(new Point(w, bottom));
            fc.PolyLineTo(pts, true, false);
        }
        line.Freeze();
        fill.Freeze();

        dc.PushOpacity(0.14);
        dc.DrawGeometry(brush, null, fill);
        dc.Pop();

        var pen = new Pen(brush, 1.8) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
