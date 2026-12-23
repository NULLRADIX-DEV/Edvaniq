using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class ReviewSelectionTests
{
    [Theory]
    [InlineData(50, 0, 0, 10, 0, 0)]
    [InlineData(0, 50, 0, 0, 5, 0)]
    [InlineData(0, 0, 50, 0, 0, 2)]
    [InlineData(0, 0, 0, 0, 0, 0)]
    public void OneSourceAlone_GetsAllFiveMinutes(int cards, int mistakes, int decayed, int cardLimit, int questions, int refresh)
    {
        var content = Of(5, cards, mistakes, decayed);

        Assert.Equal((cardLimit, questions, refresh), (content.CardLimit, content.QuestionIds.Count, content.Refresh.Count));
    }

    [Fact]
    public void EverySource_HasItsPlace_CardsFillTheRest()
    {
        var content = Of(5, 50, 50, 50);

        Assert.Equal((4, 1, 1, 5), (content.CardLimit, content.QuestionIds.Count, content.Refresh.Count, content.Minutes));
        Assert.Equal(ReviewSelection.QuestionsPerRefresh, content.Refresh[0].Count);
    }

    [Fact]
    public void FewCards_LeaveTheRestToMistakes_ThenToTopics()
    {
        var content = Of(10, 2, 3, 9);

        Assert.Equal((2, 3, 3, 10), (content.CardLimit, content.QuestionIds.Count, content.Refresh.Count, content.Minutes));
    }

    [Fact]
    public void Mistakes_ComeInTheirOrder()
    {
        Guid[] mistakes = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

        Assert.Equal(mistakes[..2], ReviewSelection.Of(2, new ReviewCards(0, []), mistakes, []).QuestionIds);
    }

    [Fact]
    public void NoReview_IsLongerThanItsMinutes_OrHasTooManyQuestions()
    {
        for (var minutes = 0; minutes <= 45; minutes++)
        {
            foreach (var (cards, mistakes, decayed) in new[] { (0, 40, 40), (3, 40, 0), (100, 7, 3), (1, 0, 40), (100, 100, 100) })
            {
                var content = Of(minutes, cards, mistakes, decayed);

                Assert.InRange(content.Minutes, 0, minutes);
                Assert.InRange(content.QuestionIds.Count + content.Refresh.Sum(topic => topic.Count), 0, ReviewSelection.MaxQuestions);
            }
        }
    }

    [Fact]
    public void LongReview_StopsAtTwentyQuestions()
    {
        var content = Of(60, 0, 40, 40);

        Assert.Equal((18, 1), (content.QuestionIds.Count, content.Refresh.Count));
    }

    // Flashcards refuses more than 100 topics, and no topics would mean all of them
    [Fact]
    public void CardTopics_AreAtMostAHundred_AndOnlyThereWithCards()
    {
        var topics = Enumerable.Range(0, 150).Select(_ => Guid.NewGuid()).ToList();

        Assert.Equal(topics.Take(100), ReviewSelection.Of(10, new ReviewCards(150, topics), [], []).CardTopicIds);
        Assert.Empty(ReviewSelection.Of(0, new ReviewCards(150, topics), [], []).CardTopicIds);
    }

    private static ReviewContent Of(int minutes, int cards, int mistakes, int decayed) =>
        ReviewSelection.Of(minutes, new ReviewCards(cards, cards > 0 ? [Guid.NewGuid()] : []), Ids(mistakes), Ids(decayed));

    private static List<Guid> Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];
}