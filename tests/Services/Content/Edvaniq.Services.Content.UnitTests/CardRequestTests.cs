using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

public sealed class CardRequestTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc);

    private static readonly (Guid, Guid)[] Material = [(Guid.NewGuid(), Guid.NewGuid()), (Guid.NewGuid(), Guid.NewGuid())];

    [Fact]
    public void NewRequest_IsPending_WithItsMaterialInOrder()
    {
        var request = Create();

        Assert.Equal((CardRequestStatus.Pending, 1, (int?)null), (request.Status, request.Round, request.NewCards));
        Assert.Equal(Material, request.Sections.Select(section => (section.DocumentId, section.SectionId)));
        Assert.Equal([0, 1], request.Sections.Select(section => section.Position));
        Assert.All(request.Sections, section => Assert.Equal("alice", section.OwnerId));
        Assert.Throws<ArgumentException>(() => CardRequest.Create("alice", Guid.NewGuid(), null, [], Now));
    }

    [Fact]
    public void RunningRound_IsNotStartedAgain()
    {
        var request = Create();

        Assert.False(request.StartAgain(null, Material[..1], Now.AddMinutes(1)));

        Assert.Equal((1, Now, 2), (request.Round, request.RequestedAt, request.Sections.Count));
    }

    [Fact]
    public void NextRound_TakesTheMaterialOfToday_AndKeepsTheKeys()
    {
        var request = Create();
        request.MarkCharged();
        request.Finish([Key(1), Key(2)], Now);

        Assert.True(request.StartAgain(null, Material[..1], Now.AddDays(1)));

        Assert.Equal((CardRequestStatus.Pending, 2, false), (request.Status, request.Round, request.Charged));
        Assert.Single(request.Sections);
        Assert.Equal([Key(1), Key(2)], request.Keys);
        request.Finish([Key(3)], Now.AddDays(1));
        Assert.Equal([Key(1), Key(2), Key(3)], request.Keys);
        Assert.Equal(1, request.NewCards);
    }

    [Fact]
    public void NothingNew_IsReady_WithZeroCards()
    {
        var request = Create();

        request.Finish([], Now);

        Assert.Equal((CardRequestStatus.Ready, 0, (string?)null), (request.Status, request.NewCards, request.SentKeys));
        Assert.Throws<InvalidOperationException>(() => request.Finish([], Now));
    }

    [Fact]
    public void Keys_AreCapped_TheOldestGo()
    {
        var request = Create();
        request.Finish([.. Enumerable.Range(0, CardRequest.MaxKeys).Select(Key)], Now);
        request.StartAgain(null, Material, Now);

        request.Finish([Key(1000)], Now);

        Assert.Equal(CardRequest.MaxKeys, request.Keys.Count);
        Assert.Equal((Key(1), Key(1000)), (request.Keys[0], request.Keys[^1]));
        Assert.InRange(request.SentKeys!.Length, 1, CardRequest.KeysMaxLength);
    }

    [Fact]
    public void Key_HasItsLength() => Assert.Throws<ArgumentException>(() => Create().Finish(["kurz"], Now));

    [Fact]
    public void NextRound_WaitsForTheLastCards_ButNotForever()
    {
        var request = Create();
        Assert.False(request.AwaitsDelivery(new HashSet<string>(), Now));
        request.Finish([Key(1), Key(2)], Now);
        request.StartAgain(null, Material, Now);

        Assert.True(request.AwaitsDelivery(new HashSet<string> { Key(1) }, Now.AddSeconds(1)));
        Assert.False(request.AwaitsDelivery(new HashSet<string> { Key(1), Key(2) }, Now.AddSeconds(1)));
        Assert.False(request.AwaitsDelivery(new HashSet<string>(), Now + CardRequest.DeliveryTime));
    }

    [Fact]
    public void Outages_WaitLongerEachTime_ThenNoMore_AndTheNextRoundStartsFresh()
    {
        var request = Create();
        TimeSpan[] delays = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];

        Assert.True(request.Postpone(Now, delays));
        Assert.Equal(Now.AddSeconds(30), request.NextAttemptAt);
        Assert.True(request.Postpone(Now, delays, TimeSpan.FromHours(2)));
        Assert.Equal(Now + Document.MaxOutageDelay, request.NextAttemptAt);
        Assert.False(request.Postpone(Now, delays));

        request.Fail(DocumentFailures.AiUnavailable);
        Assert.Equal((CardRequestStatus.Failed, 0, (DateTime?)null), (request.Status, request.Outages, request.NextAttemptAt));
        Assert.True(request.StartAgain(null, Material, Now));
        Assert.Equal(((FailureCode?)null, (string?)null), (request.FailureCode, request.FailureReason));
    }

    private static CardRequest Create() => CardRequest.Create("alice", Guid.NewGuid(), null, Material, Now);

    private static string Key(int number) => QuestionGeneration.KeyOf($"Karte {number}");
}