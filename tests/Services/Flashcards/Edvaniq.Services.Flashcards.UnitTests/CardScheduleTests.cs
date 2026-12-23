using System.Globalization;

using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

// When a rated card comes back. FsrsTests has the numbers behind it.
public class CardScheduleTests
{
    private static readonly DateTime Noon = new(2027, 1, 4, 11, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2027, 1, 4);

    [Fact]
    public void NewCard_HasNoDateYet() => AssertNew(NewCard());

    [Theory]
    [InlineData(CardRating.Again, 0)]
    [InlineData(CardRating.Hard, 1)]
    [InlineData(CardRating.Good, 2)]
    [InlineData(CardRating.Easy, 8)]
    public void FirstReview_SetsTheDay(CardRating rating, int days)
    {
        var card = NewCard();

        card.Review(rating, Noon);

        Assert.Equal(Today.AddDays(days), card.DueOn);
        Assert.Equal(Today, card.LastReviewOn);
    }

    [Fact]
    public void LearnedCard_ComesBackEarlierAfterAgainThanAfterEasy()
    {
        var (again, easy) = (NewCard(), NewCard());
        foreach (var card in new[] { again, easy })
        {
            card.Review(CardRating.Good, Noon);
            card.Review(CardRating.Good, Noon.AddDays(2));
        }

        again.Review(CardRating.Again, Noon.AddDays(13));
        easy.Review(CardRating.Easy, Noon.AddDays(13));

        Assert.Equal(Today.AddDays(13), again.DueOn);
        Assert.True(easy.DueOn > Today.AddDays(13 + 11), $"Easy comes back on {easy.DueOn}.");
    }

    [Theory]
    [InlineData(CardRating.Hard)]
    [InlineData(CardRating.Good)]
    [InlineData(CardRating.Easy)]
    public void AgainThenRemembered_IsDoneForToday(CardRating rating)
    {
        var card = NewCard();
        card.Review(CardRating.Again, Noon);

        card.Review(rating, Noon.AddMinutes(5));

        Assert.True(card.DueOn > Today, $"The card is due on {card.DueOn}.");
    }

    // Easy means January 12. From the day before the exam on nothing is capped, or the card would never be done.
    [Theory]
    [InlineData("2027-01-20", "2027-01-12")]
    [InlineData("2027-01-13", "2027-01-12")]
    [InlineData("2027-01-12", "2027-01-11")]
    [InlineData("2027-01-06", "2027-01-05")]
    [InlineData("2027-01-05", "2027-01-12")]
    [InlineData("2027-01-04", "2027-01-12")]
    [InlineData("2027-01-03", "2027-01-12")]
    [InlineData(null, "2027-01-12")]
    public void Exam_CapsTheDay_AndNothingElse(string? exam, string dueOn)
    {
        DateOnly? examDate = exam is null ? null : DateOnly.Parse(exam, CultureInfo.InvariantCulture);
        var (capped, free) = (NewCard(), NewCard());

        capped.Review(CardRating.Easy, Noon, examDate);
        free.Review(CardRating.Easy, Noon);

        Assert.Equal(DateOnly.Parse(dueOn, CultureInfo.InvariantCulture), capped.DueOn);
        Assert.Equal((free.Stability, free.Difficulty, free.LastReviewOn), (capped.Stability, capped.Difficulty, capped.LastReviewOn));
    }

    // Summer and winter in Berlin, a minute before the study day starts and right at its start.
    [Theory]
    [InlineData("2027-07-01T01:59:00Z", "2027-06-30")]
    [InlineData("2027-07-01T02:00:00Z", "2027-07-01")]
    [InlineData("2027-01-15T02:59:00Z", "2027-01-14")]
    [InlineData("2027-01-15T03:00:00Z", "2027-01-15")]
    public void StudyDay_StartsAtFourInBerlin(string utc, string studyDay)
    {
        var now = DateTime.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var today = DateOnly.Parse(studyDay, CultureInfo.InvariantCulture);
        var (again, good) = (NewCard(), NewCard());

        again.Review(CardRating.Again, now);
        good.Review(CardRating.Good, now);

        Assert.Equal((today, today), (again.LastReviewOn, again.DueOn));
        Assert.Equal((today, today.AddDays(2)), (good.LastReviewOn, good.DueOn));
    }

    [Theory]
    [InlineData("Was spaltet Wasser?", "Wasser")]
    [InlineData("Was spaltet Licht?", "wasser")]
    public void ChangedText_StartsOver(string front, string back)
    {
        var card = Learned();

        card.ChangeText($" {front} ", $"{back}\n");

        Assert.Equal((front, back), (card.Front, card.Back));
        AssertNew(card);
        var fresh = NewCard();
        foreach (var each in new[] { card, fresh })
        {
            each.Review(CardRating.Good, Noon.AddDays(5));
        }

        Assert.Equal(Schedule(fresh), Schedule(card));
    }

    [Theory]
    [InlineData("Was spaltet Licht?", "Wasser")]
    [InlineData("  Was spaltet Licht?\n", " Wasser ")]
    public void SameText_KeepsTheHistory(string front, string back)
    {
        var card = Learned();
        var before = Schedule(card);

        card.ChangeText(front, back);

        Assert.Equal(before, Schedule(card));
        Assert.Equal(("Was spaltet Licht?", "Wasser"), (card.Front, card.Back));
    }

    private static Card NewCard() => Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Noon);

    private static Card Learned()
    {
        var card = NewCard();
        card.Review(CardRating.Good, Noon);
        card.Review(CardRating.Good, Noon.AddDays(2));
        return card;
    }

    private static (double?, double?, DateOnly?, DateOnly?) Schedule(Card card) =>
        (card.Stability, card.Difficulty, card.LastReviewOn, card.DueOn);

    private static void AssertNew(Card card) => Assert.Equal((null, null, null, null), Schedule(card));
}