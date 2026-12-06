using FlashTest.Core.Localization;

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

    public bool IsRemovableUsbFlash => IsSafeFlashTarget && IsRemovable;

    public bool IsFixedUsbDrive => IsSafeFlashTarget && !IsRemovable;

    public string LettersDisplay => DriveLetters.Count > 0
        ? string.Join(", ", DriveLetters)
        : CoreLocalization.T("Без буквы", "No letter");

    public double SizeGB => SizeBytes / (1024.0 * 1024.0 * 1024.0);

    public string DisplayName
    {
        get
        {
            string fixedTag = IsFixedUsbDrive
                ? CoreLocalization.T(" [НЕ СЪЁМНЫЙ USB HDD/SSD]", " [FIXED USB HDD/SSD]")
                : string.Empty;

            return CoreLocalization.T(
                $"[Диск {DiskNumber}]{fixedTag} {Model} ({LettersDisplay}) — {SizeGB:F2} ГБ [{BusTypeName}]",
                $"[Disk {DiskNumber}]{fixedTag} {Model} ({LettersDisplay}) — {SizeGB:F2} GB [{BusTypeName}]");
        }
    }
}

