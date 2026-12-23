using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;

namespace Edvaniq.Client.UnitTests;

// #443: the order of a round
public sealed class CardRoundTests
{
    private static readonly Guid Pair = Guid.NewGuid();
    private static readonly CardInfo First = Card("Erste", Pair);
    private static readonly CardInfo Second = Card("Zweite");
    private static readonly CardInfo Reverse = Card("Umgekehrt", Pair);

    [Fact]
    public void Again_ComesBackAfterTheOthers_WithItsNextNumber()
    {
        var round = new CardRound([First, Second]);

        round.Rate(new ReviewedCard(CardRating.Again, 2));

        Assert.Equal((Second.Id, 2), (round.Current!.Id, round.Left));
        round.Rate(new ReviewedCard(CardRating.Good, 2));
        Assert.Equal((First.Id, 2), (round.Current!.Id, round.Current.NextReviewNumber));
        round.Rate(new ReviewedCard(CardRating.Easy, 3));
        Assert.Null(round.Current);
        Assert.Equal(2, round.Learned);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void Remove_TakesTheOtherDirectionOnlyWhenAsked(bool withPair, int left)
    {
        var round = new CardRound([First, Second, Reverse]);

        round.Remove(First, withPair);

        Assert.Equal((Second.Id, left), (round.Current!.Id, round.Left));
        Assert.Equal(0, round.Learned);
    }

    [Fact]
    public void Remove_WithoutAPair_LeavesOtherCardsWithoutOne()
    {
        var round = new CardRound([Second, Card("Dritte")]);

        round.Remove(Second, withPair: true);

        Assert.Equal(1, round.Left);
    }

    private static CardInfo Card(string front, Guid? pair = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), CardText.Own(front), CardText.Own("Rückseite"), CardOrigins.Generated, PairId: pair);
}