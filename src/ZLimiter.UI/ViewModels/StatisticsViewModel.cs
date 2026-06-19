using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ZLimiter.Core.Persistence;
using ZLimiter.UI.Services;
using ZLimiter.UI.Util;

namespace ZLimiter.UI.ViewModels;

/// <summary>A chart target: the whole PC, or one app's path.</summary>
public sealed class StatTarget
{
    public string Display { get; init; } = "All traffic";
    public string? Path { get; init; }
}

/// <summary>One row in the top-apps table.</summary>
public sealed class AppStatRow
{
    public ImageSource Icon { get; init; } = ProcessIconExtractor.GetIcon(null);
    public string Name { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string DownText { get; init; } = string.Empty;
    public string UpText { get; init; } = string.Empty;
    public string TotalText { get; init; } = string.Empty;
}

/// <summary>
/// Statistics page: a live traffic chart (global or a chosen app, several ranges) plus
/// long-term totals / top-apps / daily usage read from the local SQLite history.
/// The live chart is driven by a 1 Hz dispatcher timer; DB reads run off-thread so the
/// UI never freezes.
/// </summary>
public sealed class StatisticsViewModel : ObservableObject
{
    private readonly StatsStore _stats = new();
    private readonly DispatcherTimer _liveTimer;

    public StatisticsViewModel()
    {
        Targets.Add(new StatTarget { Display = "All traffic (global)", Path = null });
        _selectedTarget = Targets[0];

        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) => UpdateLiveChart();
    }

    public string[] RangeOptions { get; } = { "Live (30s)", "1 minute", "5 minutes", "1 hour", "Today" };
    public string[] StatsRangeOptions { get; } = { "Today", "Last 7 days", "Last 30 days", "All time" };

    public ObservableCollection<StatTarget> Targets { get; } = new();
    public ObservableCollection<AppStatRow> TopApps { get; } = new();

    private StatTarget _selectedTarget;
    public StatTarget SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (!SetProperty(ref _selectedTarget, value) || value is null) return;
            LiveTrafficHistory.SetTracked(value.Path);
            UpdateLiveChart();
        }
    }

    private int _selectedRangeIndex;
    public int SelectedRangeIndex
    {
        get => _selectedRangeIndex;
        set { if (SetProperty(ref _selectedRangeIndex, value)) UpdateLiveChart(); }
    }

    private int _selectedStatsRangeIndex = 2; // Last 30 days
    public int SelectedStatsRangeIndex
    {
        get => _selectedStatsRangeIndex;
        set { if (SetProperty(ref _selectedStatsRangeIndex, value)) LoadStats(); }
    }

    private double[] _liveDownValues = Array.Empty<double>();
    public double[] LiveDownValues { get => _liveDownValues; private set => SetProperty(ref _liveDownValues, value); }

    private double[] _liveUpValues = Array.Empty<double>();
    public double[] LiveUpValues { get => _liveUpValues; private set => SetProperty(ref _liveUpValues, value); }

    private string _liveDownText = "0";
    public string LiveDownText { get => _liveDownText; private set => SetProperty(ref _liveDownText, value); }

    private string _liveUpText = "0";
    public string LiveUpText { get => _liveUpText; private set => SetProperty(ref _liveUpText, value); }

    private string _totalDownText = "0 B";
    public string TotalDownText { get => _totalDownText; private set => SetProperty(ref _totalDownText, value); }

    private string _totalUpText = "0 B";
    public string TotalUpText { get => _totalUpText; private set => SetProperty(ref _totalUpText, value); }

    private double[] _dailyDownValues = Array.Empty<double>();
    public double[] DailyDownValues { get => _dailyDownValues; private set => SetProperty(ref _dailyDownValues, value); }

    private double[] _dailyUpValues = Array.Empty<double>();
    public double[] DailyUpValues { get => _dailyUpValues; private set => SetProperty(ref _dailyUpValues, value); }

    /// <summary>Called by the shell when the Statistics page becomes visible.</summary>
    public void Activate()
    {
        _liveTimer.Start();
        UpdateLiveChart();
        LoadStats();
    }

    /// <summary>Called when the page is hidden, to stop the live timer.</summary>
    public void Deactivate() => _liveTimer.Stop();

    private void UpdateLiveChart()
    {
        bool global = _selectedTarget?.Path is null;

        if (_selectedRangeIndex == 4) // Today -> last 24 hours, hourly, from the DB
        {
            var hourly = _stats.GetHourly(24, _selectedTarget?.Path);
            var d = new double[hourly.Length];
            var u = new double[hourly.Length];
            for (int i = 0; i < hourly.Length; i++) { d[i] = hourly[i].Down; u[i] = hourly[i].Up; }
            LiveDownValues = d;
            LiveUpValues = u;
            LiveDownText = SpeedFormatter.Size((long)Sum(d)) + " today";
            LiveUpText = SpeedFormatter.Size((long)Sum(u)) + " today";
            return;
        }

        int seconds = _selectedRangeIndex switch { 0 => 30, 1 => 60, 2 => 300, 3 => 3600, _ => 60 };
        var (down, up) = global ? LiveTrafficHistory.GetGlobal(seconds) : LiveTrafficHistory.GetTracked(seconds);
        LiveDownValues = down;
        LiveUpValues = up;
        LiveDownText = SpeedFormatter.Rate(down.Length > 0 ? (long)down[^1] : 0);
        LiveUpText = SpeedFormatter.Rate(up.Length > 0 ? (long)up[^1] : 0);
    }

    private long StatsFromHour() => _selectedStatsRangeIndex switch
    {
        0 => StatsStore.HourDaysAgo(0) - (StatsStore.CurrentHour() % 24), // ~start of today
        1 => StatsStore.HourDaysAgo(7),
        2 => StatsStore.HourDaysAgo(30),
        _ => 0
    };

    public void LoadStats()
    {
        long fromHour = StatsFromHour();
        var stats = _stats;
        Task.Run(() =>
        {
            var totals = stats.GetTotals(fromHour);
            var top = stats.GetTopApps(fromHour, 12);
            var daily = stats.GetDaily(StatsStore.HourDaysAgo(30));

            Application.Current?.Dispatcher.Invoke(() =>
            {
                TotalDownText = SpeedFormatter.Size(totals.Down);
                TotalUpText = SpeedFormatter.Size(totals.Up);

                TopApps.Clear();
                foreach (var a in top)
                {
                    TopApps.Add(new AppStatRow
                    {
                        Icon = ProcessIconExtractor.GetIcon(a.Path),
                        Name = string.IsNullOrWhiteSpace(a.Name) ? System.IO.Path.GetFileName(a.Path) : a.Name,
                        Detail = a.Path,
                        DownText = SpeedFormatter.Size(a.Down),
                        UpText = SpeedFormatter.Size(a.Up),
                        TotalText = SpeedFormatter.Size(a.Total)
                    });
                }

                var dd = new double[daily.Count];
                var du = new double[daily.Count];
                for (int i = 0; i < daily.Count; i++) { dd[i] = daily[i].Down; du[i] = daily[i].Up; }
                DailyDownValues = dd;
                DailyUpValues = du;
            });
        });
    }

    private static double Sum(double[] v)
    {
        double s = 0;
        for (int i = 0; i < v.Length; i++) s += v[i];
        return s;
    }

    /// <summary>Rebuilds the target dropdown from the current top apps (keeps "global").</summary>
    public void RefreshTargets()
    {
        var keep = _selectedTarget?.Path;
        Targets.Clear();
        Targets.Add(new StatTarget { Display = "All traffic (global)", Path = null });
        foreach (var a in TopApps)
            Targets.Add(new StatTarget { Display = a.Name, Path = a.Detail });

        var match = Targets.FirstOrDefault(t => t.Path == keep) ?? Targets[0];
        SelectedTarget = match;
    }
}
