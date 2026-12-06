namespace FlashTest.Core.Diagnostics;

/// <summary>
/// Estimates and formats remaining scan time from completed progress steps.
/// </summary>
public static class ScanEtaCalculator
{
    public static TimeSpan? EstimateRemaining(TimeSpan elapsed, int completedSteps, int totalSteps)
    {
        if (completedSteps <= 0 || totalSteps <= 0 || completedSteps >= totalSteps || elapsed <= TimeSpan.Zero)
            return null;

        double secondsPerStep = elapsed.TotalSeconds / completedSteps;
        double remainingSeconds = secondsPerStep * (totalSteps - completedSteps);
        if (double.IsNaN(remainingSeconds) || double.IsInfinity(remainingSeconds) || remainingSeconds < 0)
            return null;

        return TimeSpan.FromSeconds(remainingSeconds);
    }

    public static string FormatEta(TimeSpan remaining)
    {
        var rounded = TimeSpan.FromSeconds(Math.Max(0, Math.Round(remaining.TotalSeconds)));
        return rounded.TotalHours >= 1.0
            ? $"~{(int)rounded.TotalHours}:{rounded.Minutes:D2}:{rounded.Seconds:D2}"
            : $"~{rounded.Minutes:D2}:{rounded.Seconds:D2}";
    }
}

