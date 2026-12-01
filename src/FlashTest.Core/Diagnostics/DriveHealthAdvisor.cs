using FlashTest.Core.Localization;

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
                CoreLocalization.T("Проверка остановлена досрочно", "Scan stopped early"),
                CoreLocalization.T(
                    $"Успело подтвердиться {realGb:F2} ГБ живой памяти (битых участков: {report.BadRanges.Count}). Для точных рекомендаций и безопасной разметки желательно дождаться полной проверки.",
                    $"Confirmed {realGb:F2} GB of healthy storage so far (bad regions: {report.BadRanges.Count}). Let a full scan finish for accurate diagnostics and safe partitioning."),
                RecommendStopUsing: false,
                HealthyPercent: healthyPercent);
        }

        if (report.IsFakeWrapDetected)
        {
            bool tooSmall = report.RealUsableBytes < 1024L * 1024 * 1024;
            return new DriveHealthAdvice(
                DriveHealthSeverity.FakeCapacity,
                CoreLocalization.T(
                    $"Поддельный объём: реально {realGb:F2} ГБ из {reportedGb:F2} ГБ",
                    $"Counterfeit capacity: {realGb:F2} GB real out of {reportedGb:F2} GB"),
                tooSmall
                    ? CoreLocalization.T(
                        "Контроллер флешки перепрошит под завышенный объём, а реальной памяти меньше 1 ГБ. Лучше перестать пользоваться такой флешкой.",
                        "This drive controller is flashed with fake capacity and has less than 1 GB of real flash. Stop using this drive.")
                    : CoreLocalization.T(
                        $"Контроллер флешки поддельный (перезаписывает память по кругу после {realGb:F2} ГБ). Не храните на ней важные файлы — можно обрезать её до реального размера, но надёжнее заменить носитель.",
                        $"Counterfeit controller (wraps and overwrites data past {realGb:F2} GB). Do not store important files — you can trim it to real size, though replacing it is safer."),
                RecommendStopUsing: tooSmall,
                HealthyPercent: healthyPercent);
        }

        if (badPercent >= 30.0 ||
            (report.BadRanges.Count >= 4 && badPercent >= 15.0) ||
            (report.RealUsableBytes < 1024L * 1024 * 1024 && report.ReportedCapacityBytes >= 2L * 1024 * 1024 * 1024))
        {
            return new DriveHealthAdvice(
                DriveHealthSeverity.SevereDamageReplace,
                CoreLocalization.T(
                    $"Критичный износ: повреждено {badPercent:F0}% ({badGb:F2} ГБ)",
                    $"Critical wear: {badPercent:F0}% damaged ({badGb:F2} GB)"),
                CoreLocalization.T(
                    $"Умерло слишком много памяти ({badGb:F2} ГБ из {reportedGb:F2} ГБ, живых участков осталось {realGb:F2} ГБ). Флешка активно деградирует — лучше перестать ею пользоваться и не записывать на неё ISO-образы или важные файлы.",
                    $"Too much flash memory has failed ({badGb:F2} GB of {reportedGb:F2} GB; {realGb:F2} GB usable remains). Stop using this drive and avoid writing OS ISOs or critical data."),
                RecommendStopUsing: true,
                HealthyPercent: healthyPercent);
        }

        if (report.BadRanges.Count > 0)
        {
            return new DriveHealthAdvice(
                DriveHealthSeverity.MinorDefects,
                CoreLocalization.T(
                    $"Найдены битые области ({report.BadRanges.Count}), но {healthyPercent:F0}% памяти живо",
                    $"Bad regions found ({report.BadRanges.Count}), {healthyPercent:F0}% healthy"),
                CoreLocalization.T(
                    $"Повреждено {badGb:F2} ГБ. Вы можете «отрезать» битые участки во вкладке диагностики (один большой раздел или несколько живых), но не храните на этой флешке единственные копии важных документов.",
                    $"{badGb:F2} GB damaged. You can partition around the bad regions below (single largest or multiple volumes), but do not keep sole copies of vital files here."),
                RecommendStopUsing: false,
                HealthyPercent: healthyPercent);
        }

        return new DriveHealthAdvice(
            DriveHealthSeverity.Healthy,
            CoreLocalization.T("Накопитель полностью исправен (100%)", "Drive is 100% healthy"),
            CoreLocalization.T(
                "Битых участков не обнаружено. Флешка подходит для установки Windows/Linux ISO-образов и хранения файлов.",
                "No bad sectors detected. Safe for Windows/Linux ISO installation and everyday storage."),
            RecommendStopUsing: false,
            HealthyPercent: 100.0);
    }
}

