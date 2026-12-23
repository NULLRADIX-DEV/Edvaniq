using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

public class DailyCardsTests
{
    private static readonly DateTime Noon = new(2027, 1, 4, 11, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Weak = Guid.NewGuid();
    private static readonly Guid Strong = Guid.NewGuid();
    private static readonly Dictionary<Guid, int> Mastery = new() { [Weak] = 20, [Strong] = 90 };

    [Theory]
    [InlineData(1, 2)]
    [InlineData(30, 60)]
    [InlineData(DailyCards.MaxMinutes, 1440)]
    public void ACard_TakesHalfAMinute(int minutes, int cards) => Assert.Equal(cards, DailyCards.CardsIn(minutes));

    [Fact]
    public void MoreOverdueCards_ComeFirst_ThenTheWeakerTopic_ThenNewOnes()
    {
        var (older, weak, strong) = (Due(Strong, 9), Due(Weak, 5), Due(Strong, 5));
        var (firstNew, lastNew) = (New(Strong, 0), New(Weak, 1));

        var pick = DailyCards.Pick([lastNew, strong, firstNew, weak, older], Mastery, 10, 10);

        Assert.Equal([older, weak, strong, firstNew, lastNew], pick.Cards);
        Assert.Equal((0, false), (pick.RemainingDue, pick.NewCardLimitReached));
    }

    [Fact]
    public void WithoutMastery_OnlyTheDueDayCounts()
    {
        var older = Due(Strong, 9);
        Card[] same = [Due(Weak, 5), Due(Strong, 5), Due(Weak, 5), Due(Strong, 5)];

        var pick = DailyCards.Pick([.. same, older], mastery: null, 10, 10);

        Assert.Equal([older, .. same.OrderBy(card => card.Id)], pick.Cards);
    }

    // 4 reviews and 5 new cards.
    [Theory]
    [InlineData(20, 10, 4, 5, false)]
    [InlineData(20, 3, 4, 3, true)]
    [InlineData(20, 0, 4, 0, true)]
    [InlineData(6, 3, 4, 2, false)]
    [InlineData(4, 10, 4, 0, false)]
    [InlineData(3, 10, 3, 0, false)]
    [InlineData(0, 10, 0, 0, false)]
    [InlineData(-2, -1, 0, 0, true)]
    public void NeitherLimit_IsExceeded_AndTheRestStaysDue(int room, int newRoom, int reviews, int fresh, bool limitReached)
    {
        Card[] due = [.. Enumerable.Range(1, 4).Select(days => Due(Weak, days)), .. Enumerable.Range(0, 5).Select(minute => New(Weak, minute))];

        var pick = DailyCards.Pick(due, Mastery, room, newRoom);

        Assert.Equal((reviews, fresh), (pick.Cards.Count(card => card.DueOn is not null), pick.Cards.Count(card => card.DueOn is null)));
        Assert.Equal((9 - reviews - fresh, limitReached), (pick.RemainingDue, pick.NewCardLimitReached));
    }

    // Again keeps the card due today, it's no new one any more.
    [Fact]
    public void OnlyTheFirstRating_IsOfANewCard()
    {
        var card = New(Weak, 0);

        var first = Answer.Give(card, CardRating.Again, 0, null, Noon);
        var second = Answer.Give(card, CardRating.Again, 0, null, Noon);
        card.ChangeText("Neue Frage", "Antwort");
        var afterChange = Answer.Give(card, CardRating.Good, 0, null, Noon);

        Assert.Equal((true, false, true), (first.NewCard, second.NewCard, afterChange.NewCard));
    }

    private static Card New(Guid topic, int minute) => Card.Create(Guid.NewGuid(), "alice", topic, "Frage", "Antwort", Noon.AddMinutes(minute));

    private static Card Due(Guid topic, int daysAgo)
    {
        var card = New(topic, 0);
        card.Review(CardRating.Again, Noon.AddDays(-daysAgo));
        return card;
    }
}