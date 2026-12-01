using FlashTest.Core.Diagnostics;
using FlashTest.Core.Models;

namespace FlashTest.Core.Iso;

public enum IsoGateAction
{
    SafeToProceed,
    SuggestScanFirst,
    WarnBadDrive
}

public sealed record IsoSafetyEvaluation(
    IsoGateAction Action,
    string Title,
    string Message);

/// <summary>
/// Checks whether the target USB drive was verified for bad sectors before flashing an OS ISO.
/// </summary>
public static class IsoSafetyGate
{
    private const double GiB = 1024.0 * 1024.0 * 1024.0;

    public static IsoSafetyEvaluation Evaluate(
        PhysicalDriveInfo drive,
        ScanReport? lastReport,
        ScanMode? lastScanMode,
        long isoSizeBytes)
    {
        ArgumentNullException.ThrowIfNull(drive);

        if (lastReport is null || lastScanMode != ScanMode.FullReadWriteVerify || lastReport.WasCancelled)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.SuggestScanFirst,
                "Рекомендуется проверить флешку перед записью ISO",
                $"Выбранный накопитель ({drive.Model}) ещё не прошёл полную проверку памяти на битые участки.\n\n" +
                "Если на флешке есть битые сектора (например, после первых 6 ГБ), образ Windows или Linux повредится при записи или установка оборвётся с ошибкой.\n\n" +
                "Рекомендуем сначала выполнить полную проверку во вкладке «Диагностика».");
        }

        var advice = DriveHealthAdvisor.Analyze(lastReport);
        long firstHealthyBytes = lastReport.HealthyRanges.FirstOrDefault()?.LengthBytes ?? 0;

        if (advice.RecommendStopUsing || lastReport.IsFakeWrapDetected || (lastReport.BadRanges.Count > 0 && firstHealthyBytes < isoSizeBytes))
        {
            double isoGb = isoSizeBytes / GiB;
            double healthyStartGb = firstHealthyBytes / GiB;
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                "Внимание: флешка имеет серьёзные повреждения!",
                $"{advice.Title}\n\n" +
                $"Размер образа: {isoGb:F2} ГБ, а первый непрерывный живой участок от начала флешки: {healthyStartGb:F2} ГБ.\n" +
                $"{advice.Recommendation}\n\n" +
                "Запись ISO-образа на такую флешку с высокой вероятностью приведёт к повреждению установщика!");
        }

        if (lastReport.BadRanges.Count > 0)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                "На флешке есть битые участки в конце диска",
                $"Начало флешки живо ({firstHealthyBytes / GiB:F2} ГБ), чего хватает для образа ({isoSizeBytes / GiB:F2} ГБ), " +
                "но в дальней области диска есть битые блоки. Используйте режим Windows UEFI (с разделом строго в живой зоне) или учтите риск.");
        }

        return new IsoSafetyEvaluation(
            IsoGateAction.SafeToProceed,
            "Флешка проверена и исправна",
            "Память прошла полную проверку без ошибок — образ можно безопасно записывать.");
    }
}
