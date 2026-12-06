using FlashTest.Core.Diagnostics;
using FlashTest.Core.Partitioning;

namespace FlashTest.Core.Tests;

public class PartitionPlannerTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    [Fact]
    public void BuildPlan_SingleLargestHealthy_SelectsLargestRangeWithGptAlignment()
    {
        long diskSize = 32 * GiB;
        var healthy = new[]
        {
            new HealthRange(0, 6 * GiB, ChunkHealth.Healthy),
            new HealthRange(10 * GiB, 28 * GiB, ChunkHealth.Healthy)
        };

        var plan = PartitionPlanner.BuildPlan(
            diskSize,
            512,
            healthy,
            new PartitionPlanOptions(
                PartitionSelectionMode.SingleLargestHealthy,
                PartitionTableStyle.Gpt,
                FileSystemKind.ExFat,
                SafetyMarginBytes: 4 * MiB));

        var part = Assert.Single(plan.Partitions);
        Assert.Equal(10 * GiB + 4 * MiB, part.OffsetBytes);
        Assert.Equal((28 * GiB - 4 * MiB) - (10 * GiB + 4 * MiB), part.SizeBytes);
        Assert.Equal(0, part.OffsetBytes % MiB);
        Assert.Equal(0, part.SizeBytes % MiB);
    }

    [Fact]
    public void BuildPlan_AllHealthyRegions_CreatesPartitionForEveryHealthyIsland()
    {
        long diskSize = 32 * GiB;
        var healthy = new[]
        {
            new HealthRange(0, 6 * GiB, ChunkHealth.Healthy),
            new HealthRange(10 * GiB, 18 * GiB, ChunkHealth.Healthy),
            new HealthRange(20 * GiB, 32 * GiB, ChunkHealth.Healthy)
        };

        var plan = PartitionPlanner.BuildPlan(
            diskSize,
            512,
            healthy,
            new PartitionPlanOptions(
                PartitionSelectionMode.AllHealthyRegions,
                PartitionTableStyle.Gpt,
                FileSystemKind.ExFat,
                SafetyMarginBytes: 4 * MiB));

        Assert.Equal(3, plan.Partitions.Count);

        // First starts at 1 MiB (after primary GPT header) and ends 4 MiB before bad zone
        Assert.Equal(1 * MiB, plan.Partitions[0].OffsetBytes);
        Assert.Equal(6 * GiB - 4 * MiB - 1 * MiB, plan.Partitions[0].SizeBytes);

        // Middle padded on both sides
        Assert.Equal(10 * GiB + 4 * MiB, plan.Partitions[1].OffsetBytes);
        Assert.Equal(8 * GiB - 8 * MiB, plan.Partitions[1].SizeBytes);

        // Last padded on start, reserves 1 MiB at end for backup GPT header
        Assert.Equal(20 * GiB + 4 * MiB, plan.Partitions[2].OffsetBytes);
        Assert.Equal((32 * GiB - 1 * MiB) - (20 * GiB + 4 * MiB), plan.Partitions[2].SizeBytes);
    }

    [Fact]
    public void BuildPlan_SkipsHealthyFragmentsSmallerThanMinimum()
    {
        long diskSize = 10 * GiB;
        var healthy = new[]
        {
            new HealthRange(0, 5 * GiB, ChunkHealth.Healthy),
            new HealthRange(6 * GiB, 6 * GiB + 32 * MiB, ChunkHealth.Healthy)
        };

        var plan = PartitionPlanner.BuildPlan(
            diskSize,
            512,
            healthy,
            new PartitionPlanOptions(
                PartitionSelectionMode.AllHealthyRegions,
                PartitionTableStyle.Gpt,
                FileSystemKind.ExFat,
                MinimumPartitionSizeBytes: 64 * MiB,
                SafetyMarginBytes: 4 * MiB));

        var part = Assert.Single(plan.Partitions);
        Assert.Equal(1 * MiB, part.OffsetBytes);
    }

    [Fact]
    public void BuildPlan_MbrWithMoreThan4HealthyRegions_CapsAt4LargestInOffsetOrderWithWarning()
    {
        long diskSize = 32 * GiB;
        var healthy = new[]
        {
            new HealthRange(0, 2 * GiB, ChunkHealth.Healthy),
            new HealthRange(4 * GiB, 5 * GiB, ChunkHealth.Healthy),     // smallest (1 GiB) -> dropped
            new HealthRange(8 * GiB, 12 * GiB, ChunkHealth.Healthy),
            new HealthRange(16 * GiB, 22 * GiB, ChunkHealth.Healthy),
            new HealthRange(24 * GiB, 32 * GiB, ChunkHealth.Healthy)
        };

        var plan = PartitionPlanner.BuildPlan(
            diskSize,
            512,
            healthy,
            new PartitionPlanOptions(
                PartitionSelectionMode.AllHealthyRegions,
                PartitionTableStyle.Mbr,
                FileSystemKind.ExFat,
                SafetyMarginBytes: 0));

        Assert.Equal(4, plan.Partitions.Count);
        Assert.NotEmpty(plan.Warnings);
        Assert.DoesNotContain(plan.Partitions, p => p.OffsetBytes == 4 * GiB);
        Assert.True(plan.Partitions[0].OffsetBytes < plan.Partitions[1].OffsetBytes);
        Assert.True(plan.Partitions[1].OffsetBytes < plan.Partitions[2].OffsetBytes);
        Assert.True(plan.Partitions[2].OffsetBytes < plan.Partitions[3].OffsetBytes);
    }

    [Fact]
    public void BuildPlan_NoUsableHealthyRanges_ReturnsEmptyPartitionsWithWarning()
    {
        var plan = PartitionPlanner.BuildPlan(
            16 * GiB,
            512,
            [],
            new PartitionPlanOptions(
                PartitionSelectionMode.SingleLargestHealthy,
                PartitionTableStyle.Gpt,
                FileSystemKind.ExFat));

        Assert.Empty(plan.Partitions);
        Assert.NotEmpty(plan.Warnings);
    }

    [Fact]
    public void BuildPlan_FullDiskIgnoreBad_CreatesFullCapacityPartitionEvenWithoutHealthyRanges()
    {
        var plan = PartitionPlanner.BuildPlan(
            16 * GiB,
            512,
            [],
            new PartitionPlanOptions(
                PartitionSelectionMode.FullDiskIgnoreBad,
                PartitionTableStyle.Gpt,
                FileSystemKind.ExFat));

        var part = Assert.Single(plan.Partitions);
        Assert.Equal(1 * MiB, part.OffsetBytes);
        Assert.Equal(16 * GiB - 2 * MiB, part.SizeBytes);
        Assert.NotEmpty(plan.Warnings);
    }
}

