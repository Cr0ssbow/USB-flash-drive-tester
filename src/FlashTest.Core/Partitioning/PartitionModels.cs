namespace FlashTest.Core.Partitioning;

public enum PartitionSelectionMode
{
    SingleLargestHealthy,
    AllHealthyRegions,
    FullDiskIgnoreBad
}

public enum PartitionTableStyle
{
    Gpt,
    Mbr
}

public enum FileSystemKind
{
    ExFat,
    Ntfs,
    Fat32
}

public sealed record PartitionPlanOptions(
    PartitionSelectionMode Mode = PartitionSelectionMode.SingleLargestHealthy,
    PartitionTableStyle TableStyle = PartitionTableStyle.Gpt,
    FileSystemKind FileSystem = FileSystemKind.ExFat,
    long MinimumPartitionSizeBytes = 64L * 1024 * 1024,
    long AlignmentBytes = 1024L * 1024,
    long SafetyMarginBytes = 4L * 1024 * 1024);

public sealed record PlannedPartition(
    int Index,
    long OffsetBytes,
    long SizeBytes,
    FileSystemKind FileSystem,
    string Label)
{
    public double OffsetGB => OffsetBytes / (1024.0 * 1024.0 * 1024.0);
    public double EndGB => (OffsetBytes + SizeBytes) / (1024.0 * 1024.0 * 1024.0);
    public double SizeGB => SizeBytes / (1024.0 * 1024.0 * 1024.0);
}

public sealed record PartitionPlan(
    PartitionTableStyle TableStyle,
    IReadOnlyList<PlannedPartition> Partitions,
    IReadOnlyList<string> Warnings)
{
    public long TotalPlannedBytes => Partitions.Sum(p => p.SizeBytes);
}

