namespace FlashTest.Core.Diagnostics;

public enum DriveHealthSeverity
{
    Healthy,
    MinorDefects,
    SevereDamageReplace,
    FakeCapacity,
    CancelledPartial
}

public sealed record DriveHealthAdvice(
    DriveHealthSeverity Severity,
    string Title,
    string Recommendation,
    bool RecommendStopUsing,
    double HealthyPercent);

/// <summary>
/// Evaluates a scan report and produces clear, actionable user guidance on whether
/// the USB drive can be safely trimmed or should be retired.
/// </summary>
public static class DriveHealthAdvisor
{
    private const double GiB = 1024.0 * 1024.0 * 1024.0;

    public static DriveHealthAdvice Analyze(ScanReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        double reported = Math.Max(1.0, report.ReportedCapacityBytes);
        double healthyPercent = Math.Clamp(report.RealUsableBytes * 100.0 / reported, 0, 100);
        double badBytes = report.BadRanges.Sum(r => r.LengthBytes);
        double badPercent = Math.Clamp(badBytes * 100.0 / reported, 0, 100);

        double realGb = report.RealUsableBytes / GiB;
        double badGb = badBytes / GiB;
        double reportedGb = report.ReportedCapacityBytes / GiB;

        if (report.WasCancelled)
        {
            return new DriveHealthAdvice(
                DriveHealthSeverity.CancelledPartial,
                "Проверка остановлена досрочно",
                $"Успело подтвердиться {realGb:F2} ГБ живой памяти (битых участков: {report.BadRanges.Count}). " +
                "Для точных рекомендаций и безопасной разметки желательно дождаться полной проверки.",
                RecommendStopUsing: false,
                HealthyPercent: healthyPercent);
        }

        if (report.IsFakeWrapDetected)
        {
            bool tooSmall = report.RealUsableBytes < 1024L * 1024 * 1024;
            return new DriveHealthAdvice(
                DriveHealthSeverity.FakeCapacity,
                $"Поддельный объём: реально {realGb:F2} ГБ из {reportedGb:F2} ГБ",
                tooSmall
                    ? "Контроллер флешки перепрошит под завышенный объём, а реальной памяти меньше 1 ГБ. Лучше перестать пользоваться такой флешкой."
                    : $"Контроллер флешки поддельный (перезаписывает память по кругу после {realGb:F2} ГБ). Не храните на ней важные файлы — можно обрезать её до реального размера, но надёжнее заменить носитель.",
                RecommendStopUsing: tooSmall,
                HealthyPercent: healthyPercent);
        }

        if (badPercent >= 30.0 ||
            (report.BadRanges.Count >= 4 && badPercent >= 15.0) ||
            (report.RealUsableBytes < 1024L * 1024 * 1024 && report.ReportedCapacityBytes >= 2L * 1024 * 1024 * 1024))
        {
            return new DriveHealthAdvice(
                DriveHealthSeverity.SevereDamageReplace,
                $"Критичный износ: повреждено {badPercent:F0}% ({badGb:F2} ГБ)",
                $"Умерло слишком много памяти ({badGb:F2} ГБ из {reportedGb:F2} ГБ, живых участков осталось {realGb:F2} ГБ). " +
                "Флешка активно деградирует — лучше перестать ею пользоваться и не записывать на неё ISO-образы или важные файлы.",
                RecommendStopUsing: true,
                HealthyPercent: healthyPercent);
        }

        if (report.BadRanges.Count > 0)
        {
            return new DriveHealthAdvice(
                DriveHealthSeverity.MinorDefects,
                $"Найдены битые области ({report.BadRanges.Count}), но {healthyPercent:F0}% памяти живо",
                $"Повреждено {badGb:F2} ГБ. Вы можете «отрезать» битые участки во вкладке диагностики (один большой раздел или несколько живых), " +
                "но не храните на этой флешке единственные копии важных документов.",
                RecommendStopUsing: false,
                HealthyPercent: healthyPercent);
        }

        return new DriveHealthAdvice(
            DriveHealthSeverity.Healthy,
            "Накопитель полностью исправен (100%)",
            "Битых участков не обнаружено. Флешка подходит для установки Windows/Linux ISO-образов и хранения файлов.",
            RecommendStopUsing: false,
            HealthyPercent: 100.0);
    }
}

