using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

public sealed class AiProviderCheckTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Outage_NeedsTwoFailedRounds_AndCountsFromTheFirst()
    {
        var check = AiProviderCheck.Start(Now);
        check.Record(AiProviderHealth.Reachable, Now);

        check.Record(AiProviderHealth.Unreachable, Now.AddMinutes(5));
        Assert.Equal((AiProviderHealth.Reachable, Now), (check.State, check.Since));

        Assert.Equal(AiProviderHealth.Reachable, check.Record(AiProviderHealth.Unreachable, Now.AddMinutes(6)));
        Assert.Equal((AiProviderHealth.Unreachable, Now.AddMinutes(5)), (check.State, check.Since));

        check.Record(AiProviderHealth.Unreachable, Now.AddMinutes(11));
        Assert.Equal((Now.AddMinutes(5), Now.AddMinutes(11)), (check.Since, check.CheckedAt));

        Assert.Equal(AiProviderHealth.Unreachable, check.Record(AiProviderHealth.Reachable, Now.AddMinutes(16)));
        Assert.Equal((AiProviderHealth.Reachable, Now.AddMinutes(16)), (check.State, check.Since));
    }

    [Fact]
    public void FailedRounds_WithAGoodOneBetween_AreNoOutage()
    {
        var check = AiProviderCheck.Start(Now);
        check.Record(AiProviderHealth.Unreachable, Now);
        check.Record(AiProviderHealth.Reachable, Now.AddMinutes(1));
        check.Record(AiProviderHealth.Unreachable, Now.AddMinutes(6));

        Assert.Equal(AiProviderHealth.Reachable, check.State);
    }

    [Fact]
    public void RefusedKey_CountsAtOnce()
    {
        var check = AiProviderCheck.Start(Now);
        check.Record(AiProviderHealth.Refused, Now.AddMinutes(5));

        Assert.Equal((AiProviderHealth.Refused, Now.AddMinutes(5)), (check.State, check.Since));
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void OldCheck_SaysNothing(int minutes, bool fresh) =>
        Assert.Equal(fresh, AiProviderCheck.Start(Now).IsFresh(Now.AddMinutes(minutes)));
}