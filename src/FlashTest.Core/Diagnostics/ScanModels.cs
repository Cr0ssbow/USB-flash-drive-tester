namespace FlashTest.Core.Diagnostics;

public enum ScanMode
{
    FullReadWriteVerify,
    ReadOnlySpeedTest
}

public enum ScanPhase
{
    Writing,
    Verifying,
    ReadingOnly,
    Completed,
    Cancelled
}

public enum ChunkHealth
{
    Pending,
    Written,
    Healthy,
    BadWrite,
    BadRead,
    BadVerify,
    FakeWrap
}

public sealed record ScanOptions(
    ScanMode Mode = ScanMode.FullReadWriteVerify,
    int ChunkSizeBytes = 16 * 1024 * 1024,
    bool SkipDeadZones = true);

public sealed record ChunkResult(
    int Index,
    long OffsetBytes,
    long LengthBytes,
    ChunkHealth Health,
    double? WriteSpeedMBps,
    double? ReadSpeedMBps,
    string? Details = null);

public sealed record HealthRange(
    long StartBytes,
    long EndBytes,
    ChunkHealth Health)
{
    public long LengthBytes => EndBytes - StartBytes;
    public double StartGB => StartBytes / (1024.0 * 1024.0 * 1024.0);
    public double EndGB => EndBytes / (1024.0 * 1024.0 * 1024.0);
    public double LengthGB => LengthBytes / (1024.0 * 1024.0 * 1024.0);
}

public sealed record ScanProgress(
    ScanPhase Phase,
    int CompletedSteps,
    int TotalSteps,
    double CurrentSpeedMBps,
    ChunkResult? LatestChunk,
    string StatusMessage,
    string? LogEntry = null);

public sealed record ScanReport(
    long ReportedCapacityBytes,
    long RealUsableBytes,
    bool IsFakeWrapDetected,
    double AverageWriteMBps,
    double PeakWriteMBps,
    double AverageReadMBps,
    double PeakReadMBps,
    IReadOnlyList<ChunkResult> Chunks,
    IReadOnlyList<HealthRange> HealthyRanges,
    IReadOnlyList<HealthRange> BadRanges,
    bool WasCancelled);

