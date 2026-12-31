using System.Media;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace SearchFlow.Services;

public partial class QuickTimerService
{
    private readonly DispatcherTimer _timer;
    private DateTime _endUtc;

    public bool IsRunning { get; private set; }
    public string ActiveLabel { get; private set; } = string.Empty;
    public TimeSpan Remaining => IsRunning ? MaxZero(_endUtc - DateTime.UtcNow) : TimeSpan.Zero;

    public event Action<TimeSpan, string>? Ticked;
    public event Action<string>? Finished;
    public event Action? Stopped;

    public QuickTimerService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
    }

    public void Start(TimeSpan duration, string label)
    {
        if (duration <= TimeSpan.Zero) return;
        ActiveLabel = string.IsNullOrWhiteSpace(label) ? "Timer" : label.Trim();
        _endUtc = DateTime.UtcNow + duration;
        IsRunning = true;
        _timer.Start();
        Ticked?.Invoke(duration, ActiveLabel);
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _timer.Stop();
        Stopped?.Invoke();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var rem = _endUtc - DateTime.UtcNow;
        if (rem <= TimeSpan.Zero)
        {
            var finishedLabel = ActiveLabel;
            IsRunning = false;
            _timer.Stop();
            try { SystemSounds.Exclamation.Play(); } catch { }
            Finished?.Invoke(finishedLabel);
            Stopped?.Invoke();
            return;
        }
        Ticked?.Invoke(rem, ActiveLabel);
    }

    private static TimeSpan MaxZero(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;

    public static string FormatRemaining(TimeSpan t)
    {
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static bool TryParseTimerArgs(string rawArgs, out TimeSpan duration, out string label)
    {
        duration = TimeSpan.Zero;
        label = string.Empty;
        var input = rawArgs.Trim();
        if (string.IsNullOrEmpty(input)) return false;

        var parts = input.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var spec = parts[0].ToLowerInvariant();
        label = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        // Compound e.g. 1h30m, 2m30s
        var matches = DurationTokenRegex().Matches(spec);
        if (matches.Count > 0 && string.Concat(matches.Select(m => m.Value)) == spec)
        {
            double totalSec = 0;
            foreach (Match m in matches)
            {
                if (!double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double val) || val <= 0)
                    return false;
                totalSec += m.Groups[2].Value switch
                {
                    "h" => val * 3600,
                    "m" => val * 60,
                    "s" => val,
                    _ => 0
                };
            }
            if (totalSec > 0 && totalSec <= 86400 * 7)
            {
                duration = TimeSpan.FromSeconds(totalSec);
                return true;
            }
            return false;
        }

        // Plain number => minutes
        if (double.TryParse(spec, System.Globalization.CultureInfo.InvariantCulture, out double mins) && mins > 0 && mins <= 1440)
        {
            duration = TimeSpan.FromMinutes(mins);
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)([hms])")]
    private static partial Regex DurationTokenRegex();
}
