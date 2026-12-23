using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class ReviewTimeTests
{
    [Fact]
    public void EveryBlock_CountsOnce_AndNeverBelowZero()
    {
        var (block, other) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(10, ReviewTime.Left(10, []));
        Assert.Equal(6, ReviewTime.Left(10, [new(block, 4), new(block, 4)]));
        Assert.Equal(3, ReviewTime.Left(10, [new(block, 4), new(other, 3)]));
        Assert.Equal(0, ReviewTime.Left(10, [new(block, 8), new(other, 8)]));
    }
}