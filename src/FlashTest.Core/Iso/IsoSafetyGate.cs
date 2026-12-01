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
/// Checks whether the target USB drive was verified via a full read/write scan
/// before downloading or installing OS ISO images / Media Creation Tool.
/// </summary>
public static class IsoSafetyGate
{
    private const double GiB = 1024.0 * 1024.0 * 1024.0;

    public static IsoSafetyEvaluation Evaluate(
        PhysicalDriveInfo? drive,
        ScanReport? lastReport,
        ScanMode? lastScanMode,
        long isoSizeBytes = 0)
    {
        if (drive is null)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.SuggestScanFirst,
                "Рекомендуется сначала выбрать и полностью проверить флешку",
                "Вы ещё не выбрали и не проверили USB-флешку через полную проверку. " +
                "Перед установкой ISO или запуском Media Creation Tool лучше убедиться, что на флешке нет битых разделов.");
        }

        if (lastReport is null || lastScanMode != ScanMode.FullReadWriteVerify || lastReport.WasCancelled)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.SuggestScanFirst,
                "Рекомендуется проверить флешку перед установкой ISO / MCT",
                $"Выбранная флешка ({drive.Model}) ещё не прошла «Полную проверку (Запись + Чтение)».\n\n" +
                "Если на ней есть битые участки (например, после первых 6 ГБ), скачанный ISO или образ из Media Creation Tool повредится при записи.\n\n" +
                "Рекомендуем сначала выполнить полную проверку во вкладке «Проверка и разделы».");
        }

        var advice = DriveHealthAdvisor.Analyze(lastReport);
        long firstHealthyBytes = lastReport.HealthyRanges.FirstOrDefault()?.LengthBytes ?? 0;

        if (advice.RecommendStopUsing || lastReport.IsFakeWrapDetected || (isoSizeBytes > 0 && lastReport.BadRanges.Count > 0 && firstHealthyBytes < isoSizeBytes))
        {
            double healthyStartGb = firstHealthyBytes / GiB;
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                "Внимание: флешка имеет серьёзные повреждения!",
                $"{advice.Title}\n\n" +
                $"Первый непрерывный живой участок от начала флешки: {healthyStartGb:F2} ГБ. " +
                $"{advice.Recommendation}");
        }

        if (lastReport.BadRanges.Count > 0)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                "На флешке обнаружены битые участки",
                $"Начало флешки живо ({firstHealthyBytes / GiB:F2} ГБ), но дальше есть битые области ({lastReport.BadRanges.Count}). " +
                "Перед записью ISO/MCT лучше сначала обрезать битые участки или взять полностью исправную флешку.");
        }

        return new IsoSafetyEvaluation(
            IsoGateAction.SafeToProceed,
            "Флешка прошла полную проверку и исправна",
            "Битых участков не обнаружено — можно смело скачивать образ / MCT и записывать на эту флешку.");
    }
}
