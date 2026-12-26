using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public sealed class SessionReviewsTests
{
    private static readonly DateOnly Day = new(2026, 11, 16);

    private readonly PlanWorld world = new();

    [Fact]
    public async Task Review_HasOnlyWhatBelongsToItsGoal()
    {
        var (goal, other) = (world.AddGoal("Frei"), world.AddGoal("Prüfung", new DateOnly(2026, 12, 1)));
        var (topic, foreign) = (world.AddTopic(goal), world.AddTopic(other));
        var question = Guid.NewGuid();
        world.Due = new([new(topic, 1, 0), new(foreign, 7, 0)], 10);
        world.Mistakes[goal] = [new(question, topic, false), new(Guid.NewGuid(), foreign, false)];
        world.Decayed[goal] = [topic, foreign];

        var review = await ComposeAsync(goal, 10);

        Assert.Equal((1, ReviewSources.None), (review.CardLimit, review.Missing));
        Assert.Equal([topic], review.CardTopicIds);
        Assert.Equal([question], review.QuestionIds);
        Assert.Equal([topic], review.Refresh.Select(entry => entry.TopicId));
        Assert.Equal([goal, goal], world.ReviewCalls);
    }

    [Fact]
    public async Task Mistakes_SavedAsCardOrOnNewTopics_AreNoQuestions()
    {
        var goal = world.AddGoal("Frei");
        var (known, fresh) = (world.AddTopic(goal), world.AddTopic(goal, 0, TopicState.New));
        world.Mistakes[goal] = [new(Guid.NewGuid(), known, SavedAsCard: true), new(Guid.NewGuid(), fresh, false)];

        Assert.Empty((await ComposeAsync(goal, 10)).QuestionIds);
    }

    [Fact]
    public async Task MissingSource_IsNamed_AndTheOthersFillTheReview()
    {
        var goal = world.AddGoal("Frei");
        var topic = world.AddTopic(goal);
        world.Due = null;
        world.Mistakes[goal] = null;
        world.Decayed[goal] = [topic];

        var review = await ComposeAsync(goal, 5);

        Assert.Equal(ReviewSources.Cards | ReviewSources.Mistakes, review.Missing);
        Assert.Equal([new ReviewRefresh(topic, 2)], review.Refresh);
    }

    [Fact]
    public async Task WithoutLearningEngine_OnlyRatedCards_AndNobodyElseIsAsked()
    {
        var goal = world.AddGoal("Frei");
        var topic = world.AddTopic(goal);
        world.Due = new([new(topic, 5, 3)], 10);
        world.Standings = null;

        var review = await ComposeAsync(goal, 10);

        Assert.Equal((2, ReviewSources.Mistakes | ReviewSources.Decayed), (review.CardLimit, review.Missing));
        Assert.Empty(world.ReviewCalls);
    }

    [Fact]
    public async Task WithoutMinutes_TheReviewIsEmpty_AndNobodyIsAsked()
    {
        var goal = world.AddGoal("Frei");
        world.Due = new([new(world.AddTopic(goal), 5, 0)], 10);

        var review = await ComposeAsync(goal, 0);

        Assert.Equal((0, 0, ReviewSources.None), (review.CardLimit, review.Minutes, review.Missing));
        Assert.Empty(world.ReviewCalls);
    }

    [Fact]
    public async Task CardsOfTheDay_CoverEveryGoalAheadOfItsExam_WithOneLimitForNewOnes()
    {
        var (free, ahead) = (world.AddGoal("Frei"), world.AddGoal("Bald", Day.AddDays(3)));
        var (today, over) = (world.AddGoal("Heute", Day), world.AddGoal("Vorbei", Day.AddDays(-1)));
        world.Due = new([new(world.AddTopic(free), 9, 8), new(world.AddTopic(ahead), 8, 8), new(world.AddTopic(today), 5, 0), new(world.AddTopic(over), 5, 0)], 10);

        Assert.Equal(1 + 10, (await world.Plans().TodayWithCardsAsync(TestContext.Current.CancellationToken)).CardsToReview);
    }

    // #449: /cards/due counts them, the plan doesn't
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardsOfTheDay_LeaveOutACompletedGoal(bool anotherGoal)
    {
        var over = world.AddGoal("Vorbei", Day.AddDays(-1));
        var due = new List<DueCardsOfTopic> { new(world.AddTopic(over), 5, 2) };
        if (anotherGoal)
        {
            due.Add(new(world.AddTopic(world.AddGoal("Frei")), 3, 0));
        }

        world.Due = new(due, 10);
        world.Complete(over);

        Assert.Equal(anotherGoal ? 3 : 0, (await world.Plans().TodayWithCardsAsync(TestContext.Current.CancellationToken)).CardsToReview);
    }

    [Fact]
    public async Task OnlyThePlanWithCards_AsksFlashcards()
    {
        world.AddTopic(world.AddGoal("Frei"));

        await world.Plans().TodayAsync(TestContext.Current.CancellationToken);
        await world.Plans().WeekAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, world.CardCalls);

        await world.Plans().TodayWithCardsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, world.CardCalls);
    }

    private async Task<Review> ComposeAsync(Guid goal, int minutes)
    {
        var session = Session.StartBonus(Guid.NewGuid(), PlanWorld.Owner, goal, Guid.NewGuid(), Day, Guid.NewGuid(), world.Now);
        var today = await world.Plans().TodayWithCardsAsync(TestContext.Current.CancellationToken);
        return await world.Reviews().ComposeAsync(session, minutes, today, TestContext.Current.CancellationToken);
    }
}