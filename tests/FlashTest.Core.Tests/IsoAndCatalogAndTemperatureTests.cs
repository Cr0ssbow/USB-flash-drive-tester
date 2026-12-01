using System.Runtime.Versioning;
using FlashTest.Core.Abstractions;
using FlashTest.Core.Diagnostics;
using FlashTest.Core.Downloads;
using FlashTest.Core.Iso;
using FlashTest.Core.Models;
using FlashTest.Core.Windows;

namespace FlashTest.Core.Tests;

[SupportedOSPlatform("windows")]
public class IsoAndCatalogAndTemperatureTests
{
    private const long GiB = 1024L * 1024L * 1024L;

    private static PhysicalDriveInfo MakeUsbDrive(int diskNumber = 2, long sizeBytes = 32 * GiB)
        => new(diskNumber, $@"\\.\PhysicalDrive{diskNumber}", "Test USB", "USB", true, true, false, sizeBytes, 512, ["E:"]);

    [Fact]
    public void IsoSafetyGate_UncheckedDrive_PromptsUserToScanFirst()
    {
        var drive = MakeUsbDrive();
        var result = IsoSafetyGate.Evaluate(drive, lastReport: null, lastScanMode: null, isoSizeBytes: 5 * GiB);

        Assert.Equal(IsoGateAction.SuggestScanFirst, result.Action);
    }

    [Fact]
    public void IsoSafetyGate_ReadOnlyScanOnly_StillPromptsForFullWriteCheck()
    {
        var drive = MakeUsbDrive();
        var report = new ScanReport(32 * GiB, 32 * GiB, false, 0, 0, 30, 35, [], [new HealthRange(0, 32 * GiB, ChunkHealth.Healthy)], [], false);

        var result = IsoSafetyGate.Evaluate(drive, report, ScanMode.ReadOnlySpeedTest, isoSizeBytes: 5 * GiB);

        Assert.Equal(IsoGateAction.SuggestScanFirst, result.Action);
    }

    [Fact]
    public void IsoSafetyGate_SeverelyDamagedDrive_WarnsNotToUse()
    {
        var drive = MakeUsbDrive();
        var report = new ScanReport(
            32 * GiB, 2 * GiB, false, 10, 12, 20, 25,
            [],
            [new HealthRange(0, 2 * GiB, ChunkHealth.Healthy)],
            [new HealthRange(2 * GiB, 32 * GiB, ChunkHealth.BadWrite)],
            false);

        var result = IsoSafetyGate.Evaluate(drive, report, ScanMode.FullReadWriteVerify, isoSizeBytes: 5 * GiB);

        Assert.Equal(IsoGateAction.WarnBadDrive, result.Action);
    }

    [Fact]
    public void IsoSafetyGate_HealthyCheckedDrive_AllowsProceed()
    {
        var drive = MakeUsbDrive();
        var report = new ScanReport(
            32 * GiB, 32 * GiB, false, 15, 20, 40, 45,
            [],
            [new HealthRange(0, 32 * GiB, ChunkHealth.Healthy)],
            [],
            false);

        var result = IsoSafetyGate.Evaluate(drive, report, ScanMode.FullReadWriteVerify, isoSizeBytes: 5 * GiB);

        Assert.Equal(IsoGateAction.SafeToProceed, result.Action);
    }

    [Fact]
    public void ParseLatestUbuntuIsoFileName_SelectsHighestPointRelease()
    {
        const string html = """
            <a href="ubuntu-24.04.3-desktop-amd64.iso">24.04.3</a>
            <a href="ubuntu-24.04.4-desktop-amd64.iso">24.04.4</a>
            <a href="ubuntu-24.04.5.1-desktop-amd64.iso">24.04.5.1</a>
            <a href="ubuntu-24.04.5-live-server-amd64.iso">24.04.5 server</a>
            """;

        string? desktop = DownloadCatalogService.ExtractLatestUbuntuIsoName(html, "24.04", isServer: false);
        string? server = DownloadCatalogService.ExtractLatestUbuntuIsoName(html, "24.04", isServer: true);

        Assert.Equal("ubuntu-24.04.5.1-desktop-amd64.iso", desktop);
        Assert.Equal("ubuntu-24.04.5-live-server-amd64.iso", server);
    }

    [Fact]
    public void ParseOvgorskiyBuilds_ExtractsActiveBuildsAndSkipsCommentedBlocks()
    {
        const string sampleHtml = """
            <div>
              <h3>Microsoft&reg; Windows&reg; 11 Pro 26H2 RU by OVGorskiy 10.2026&nbsp;</h3>
              <p>Описание <a href="https://forum.ovgorskiy.ru/viewtopic.php?f=35&t=5708">на форуме</a></p>
            </div>
            <!--
            <div>
              <h3>Microsoft&reg; Windows 7 SP1 Old 2024</h3>
              <p><a href="https://forum.ovgorskiy.ru/viewtopic.php?f=22&t=1111">на форуме</a></p>
            </div>
            -->
            <div>
              <h4>Microsoft&reg; Windows&reg; 10 Enterprise LTSC 21H2 RU by OVGorskiy 11.2026</h4>
              <p><a href="//forum.ovgorskiy.ru/viewtopic.php?f=34&t=5714">на форуме</a></p>
            </div>
            """;

        var builds = DownloadCatalogService.ParseOvgorskiyHomepage(sampleHtml);

        Assert.Equal(2, builds.Count);
        Assert.Contains("Windows 11 Pro 26H2", builds[0].Title);
        Assert.Equal("https://forum.ovgorskiy.ru/viewtopic.php?f=35&t=5708", builds[0].ForumTopicUrl);
        Assert.Contains("Windows 10 Enterprise LTSC", builds[1].Title);
        Assert.Equal("https://forum.ovgorskiy.ru/viewtopic.php?f=34&t=5714", builds[1].ForumTopicUrl);
    }

    [Fact]
    public void ExtractCloudMirrors_FindsYandexAndMailRuLinks()
    {
        const string forumHtml = """
            <a href="https://cloud.mail.ru/public/UoEK/aUY49qeFL">Mail.ru</a>
            <a href="https://disk.yandex.ru/d/TCeDJK5eqpysGg">Яндекс Диск</a>
            <a href="https://disk.yandex.ru/d/TCeDJK5eqpysGg">Duplicate</a>
            """;

        var mirrors = DownloadCatalogService.ExtractCloudMirrors(forumHtml);

        Assert.Equal(2, mirrors.Count);
        Assert.Contains(mirrors, m => m.Provider == "Облако Mail.ru" && m.Url == "https://cloud.mail.ru/public/UoEK/aUY49qeFL");
        Assert.Contains(mirrors, m => m.Provider == "Яндекс.Диск" && m.Url == "https://disk.yandex.ru/d/TCeDJK5eqpysGg");
    }

    [Fact]
    public void TemperatureParser_ReadsValidCelsius_AndRejectsSentinel()
    {
        byte[] buffer = new byte[48];
        // InfoCount = 1 at offset 12
        BitConverter.GetBytes((ushort)1).CopyTo(buffer, 12);
        // Critical = 70 at offset 8, Warning = 60 at offset 10
        BitConverter.GetBytes((short)70).CopyTo(buffer, 8);
        BitConverter.GetBytes((short)60).CopyTo(buffer, 10);
        // STORAGE_TEMPERATURE_INFO starts at 24; Temperature (short) is at 24 + 2 = 26
        BitConverter.GetBytes((short)41).CopyTo(buffer, 26);

        var reading = WindowsDriveTemperatureReader.ParseDescriptor(buffer);
        Assert.True(reading.IsSupported);
        Assert.Equal(41, reading.Celsius);
        Assert.Equal(60, reading.WarningCelsius);
        Assert.Equal(70, reading.CriticalCelsius);

        // Sentinel 0x8000 (short.MinValue) means sensor invalid
        BitConverter.GetBytes(short.MinValue).CopyTo(buffer, 26);
        var unsupported = WindowsDriveTemperatureReader.ParseDescriptor(buffer);
        Assert.False(unsupported.IsSupported);
        Assert.Null(unsupported.Celsius);
    }

    [Fact]
    public async Task WriteRawIsoToDeviceAsync_StreamsAlignedBytesAndPadsTailSector()
    {
        string tempIso = Path.GetTempFileName();
        try
        {
            byte[] isoBytes = new byte[1200]; // Not a multiple of 512
            Random.Shared.NextBytes(isoBytes);
            await File.WriteAllBytesAsync(tempIso, isoBytes);

            byte[] writtenTarget = new byte[4096];
            var fakeDevice = new MemoryTargetDevice(writtenTarget);

            await UsbIsoWriter.WriteRawIsoToDeviceAsync(tempIso, fakeDevice);

            Assert.Equal(isoBytes, writtenTarget.AsSpan(0, isoBytes.Length).ToArray());
            // Remaining bytes in the padded final 512-byte sector (1200..1536) must be zero
            Assert.All(writtenTarget.AsSpan(isoBytes.Length, 1536 - isoBytes.Length).ToArray(), b => Assert.Equal(0, b));
        }
        finally
        {
            File.Delete(tempIso);
        }
    }

    private sealed class MemoryTargetDevice(byte[] storage) : IBlockDevice
    {
        public long SizeBytes => storage.Length;
        public int SectorSize => 512;

        public Task<int> ReadAsync(long offsetBytes, Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            storage.AsSpan((int)offsetBytes, buffer.Length).CopyTo(buffer.Span);
            return Task.FromResult(buffer.Length);
        }

        public Task WriteAsync(long offsetBytes, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.CopyTo(storage.AsSpan((int)offsetBytes, buffer.Length));
            return Task.CompletedTask;
        }

        public void Flush() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Dispose() { }
    }
}
