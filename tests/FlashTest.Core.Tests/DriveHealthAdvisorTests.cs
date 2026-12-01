using FlashTest.Core.Diagnostics;

namespace FlashTest.Core.Tests;

public class DriveHealthAdvisorTests
{
    private const long GiB = 1024L * 1024L * 1024L;

    [Fact]
    public void Analyze_AllHealthy_ReturnsHealthyAndNoStopRecommendation()
    {
        var report = new ScanReport(
            32 * GiB, 32 * GiB, false, 15, 20, 40, 45,
            [],
            [new HealthRange(0, 32 * GiB, ChunkHealth.Healthy)],
            [],
            false);

        var advice = DriveHealthAdvisor.Analyze(report);

        Assert.Equal(DriveHealthSeverity.Healthy, advice.Severity);
        Assert.False(advice.RecommendStopUsing);
        Assert.Equal(100.0, advice.HealthyPercent, precision: 1);
    }

    [Fact]
    public void Analyze_MoreThan30PercentBad_RecommendsStopUsingDrive()
    {
        var report = new ScanReport(
            32 * GiB, 6 * GiB, false, 12, 18, 30, 35,
            [],
            [new HealthRange(0, 6 * GiB, ChunkHealth.Healthy)],
            [new HealthRange(6 * GiB, 32 * GiB, ChunkHealth.BadWrite)],
            false);

        var advice = DriveHealthAdvisor.Analyze(report);

        Assert.Equal(DriveHealthSeverity.SevereDamageReplace, advice.Severity);
        Assert.True(advice.RecommendStopUsing);
        Assert.Contains("перестать", advice.Recommendation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Analyze_MinorDefectUnder30Percent_RecommendsPartitionTrim()
    {
        var report = new ScanReport(
            32 * GiB, 28 * GiB, false, 14, 18, 35, 40,
            [],
            [new HealthRange(0, 28 * GiB, ChunkHealth.Healthy)],
            [new HealthRange(28 * GiB, 32 * GiB, ChunkHealth.BadWrite)],
            false);

        var advice = DriveHealthAdvisor.Analyze(report);

        Assert.Equal(DriveHealthSeverity.MinorDefects, advice.Severity);
        Assert.False(advice.RecommendStopUsing);
    }

    [Fact]
    public void Analyze_FakeWrapDrive_FlagsFakeCapacity()
    {
        var report = new ScanReport(
            64 * GiB, 8 * GiB, true, 12, 16, 25, 30,
            [],
            [new HealthRange(0, 8 * GiB, ChunkHealth.Healthy)],
            [new HealthRange(8 * GiB, 64 * GiB, ChunkHealth.FakeWrap)],
            false);

        var advice = DriveHealthAdvisor.Analyze(report);

        Assert.Equal(DriveHealthSeverity.FakeCapacity, advice.Severity);
        Assert.Contains("поддель", advice.Recommendation, StringComparison.OrdinalIgnoreCase);
    }
}

