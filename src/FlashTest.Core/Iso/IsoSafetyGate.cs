using FlashTest.Core.Diagnostics;
using FlashTest.Core.Localization;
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
                CoreLocalization.T(
                    "Рекомендуется сначала выбрать и полностью проверить флешку",
                    "Recommended: select and run a Full Check on your USB drive first"),
                CoreLocalization.T(
                    "Вы ещё не выбрали и не проверили USB-флешку через полную проверку. Перед установкой ISO или запуском Media Creation Tool лучше убедиться, что на флешке нет битых разделов.",
                    "You haven't selected or fully tested a USB drive yet. Before installing an ISO or running Media Creation Tool, make sure the drive has no bad sectors."));
        }

        if (lastReport is null || lastScanMode != ScanMode.FullReadWriteVerify || lastReport.WasCancelled)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.SuggestScanFirst,
                CoreLocalization.T(
                    "Рекомендуется проверить флешку перед установкой ISO / MCT",
                    "Recommended: run Full Check before installing ISO / MCT"),
                CoreLocalization.T(
                    $"Выбранная флешка ({drive.Model}) ещё не прошла «Полную проверку (Запись + Чтение)».\n\nЕсли на ней есть битые участки (например, после первых 6 ГБ), скачанный ISO или образ из Media Creation Tool повредится при записи.\n\nРекомендуем сначала выполнить полную проверку во вкладке «Проверка и разделы».",
                    $"Selected drive ({drive.Model}) has not completed a \"Full Check (Write + Read)\" yet.\n\nIf it has bad blocks (for example after the first 6 GB), the downloaded ISO or Media Creation Tool image can get corrupted when written.\n\nWe recommend running a full scan in the \"Check & Partitions\" tab first."));
        }

        var advice = DriveHealthAdvisor.Analyze(lastReport);
        long firstHealthyBytes = lastReport.HealthyRanges.FirstOrDefault()?.LengthBytes ?? 0;

        if (advice.RecommendStopUsing || lastReport.IsFakeWrapDetected || (isoSizeBytes > 0 && lastReport.BadRanges.Count > 0 && firstHealthyBytes < isoSizeBytes))
        {
            double healthyStartGb = firstHealthyBytes / GiB;
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                CoreLocalization.T(
                    "Внимание: флешка имеет серьёзные повреждения!",
                    "Warning: this USB drive has severe damage!"),
                CoreLocalization.T(
                    $"{advice.Title}\n\nПервый непрерывный живой участок от начала флешки: {healthyStartGb:F2} ГБ. {advice.Recommendation}",
                    $"{advice.Title}\n\nFirst contiguous healthy region from start: {healthyStartGb:F2} GB. {advice.Recommendation}"));
        }

        if (lastReport.BadRanges.Count > 0)
        {
            return new IsoSafetyEvaluation(
                IsoGateAction.WarnBadDrive,
                CoreLocalization.T(
                    "На флешке обнаружены битые участки",
                    "Bad sectors were detected on this USB drive"),
                CoreLocalization.T(
                    $"Начало флешки живо ({firstHealthyBytes / GiB:F2} ГБ), но дальше есть битые области ({lastReport.BadRanges.Count}). Перед записью ISO/MCT лучше сначала обрезать битые участки или взять полностью исправную флешку.",
                    $"The start of the drive is healthy ({firstHealthyBytes / GiB:F2} GB), but {lastReport.BadRanges.Count} bad region(s) exist further on. Trim the bad regions first or use a fully healthy drive."));
        }

        return new IsoSafetyEvaluation(
            IsoGateAction.SafeToProceed,
            CoreLocalization.T(
                "Флешка прошла полную проверку и исправна",
                "USB drive passed Full Check and is completely healthy"),
            CoreLocalization.T(
                "Битых участков не обнаружено — можно смело скачивать образ / MCT и записывать на эту флешку.",
                "No bad areas detected — you can safely download the ISO / MCT and write it to this drive."));
    }
}
