using FlashTest.Core.Diagnostics;

namespace FlashTest.Core.Tests;

public class BlockPatternGeneratorTests
{
    [Fact]
    public void FillBlock_And_VerifyBlock_SucceedsForMatchingOffsetAndSeed()
    {
        const int sectorSize = 512;
        const long offset = 4L * 1024 * 1024;
        const uint seed = 0x1234ABCD;
        var buffer = new byte[4096];

        BlockPatternGenerator.FillBlock(buffer, offset, sectorSize, seed);
        var result = BlockPatternGenerator.VerifyBlock(buffer, offset, sectorSize, seed);

        Assert.True(result.IsExactMatch);
        Assert.Null(result.WrappedFromOffsetBytes);
    }

    [Fact]
    public void VerifyBlock_DetectsCorruptedByte()
    {
        const int sectorSize = 512;
        const long offset = 1024 * 1024;
        const uint seed = 42;
        var buffer = new byte[4096];

        BlockPatternGenerator.FillBlock(buffer, offset, sectorSize, seed);
        buffer[1500] ^= 0xFF;

        var result = BlockPatternGenerator.VerifyBlock(buffer, offset, sectorSize, seed);

        Assert.False(result.IsExactMatch);
        Assert.Null(result.WrappedFromOffsetBytes);
    }

    [Fact]
    public void VerifyBlock_DetectsWrapAroundFromLaterOffset()
    {
        const int sectorSize = 512;
        const long expectedOffset = 0;
        const long writtenLaterOffset = 6L * 1024 * 1024 * 1024;
        const uint seed = 999;
        var buffer = new byte[4096];

        BlockPatternGenerator.FillBlock(buffer, writtenLaterOffset, sectorSize, seed);

        var result = BlockPatternGenerator.VerifyBlock(buffer, expectedOffset, sectorSize, seed);

        Assert.False(result.IsExactMatch);
        Assert.Equal(writtenLaterOffset, result.WrappedFromOffsetBytes);
    }

    [Fact]
    public void VerifyBlock_IgnoresOldRunSeedWhenDetectingWrapAround()
    {
        const int sectorSize = 512;
        const long expectedOffset = 0;
        const long oldOffset = 6L * 1024 * 1024 * 1024;
        var buffer = new byte[4096];

        BlockPatternGenerator.FillBlock(buffer, oldOffset, sectorSize, runSeed: 111);

        var result = BlockPatternGenerator.VerifyBlock(buffer, expectedOffset, sectorSize, runSeed: 222);

        Assert.False(result.IsExactMatch);
        Assert.Null(result.WrappedFromOffsetBytes);
    }
}
