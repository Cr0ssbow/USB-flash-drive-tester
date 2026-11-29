namespace FlashTest.Core.Models;

public sealed record PhysicalDriveInfo(
    int DiskNumber,
    string DevicePath,
    string Model,
    string BusTypeName,
    bool IsRemovable,
    bool IsUsb,
    bool IsSystemOrBoot,
    long SizeBytes,
    int SectorSize,
    IReadOnlyList<string> DriveLetters)
{
    public bool IsSafeFlashTarget => IsUsb && !IsSystemOrBoot && SizeBytes > 0;

    public string LettersDisplay => DriveLetters.Count > 0
        ? string.Join(", ", DriveLetters)
        : "Без буквы";

    public double SizeGB => SizeBytes / (1024.0 * 1024.0 * 1024.0);

    public string DisplayName =>
        $"[Диск {DiskNumber}] {Model} ({LettersDisplay}) — {SizeGB:F2} ГБ [{BusTypeName}]";
}

