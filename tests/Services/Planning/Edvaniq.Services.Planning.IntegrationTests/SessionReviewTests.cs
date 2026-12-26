using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #458: the review of a session, put together from Flashcards, Assessment and LearningEngine
public sealed class SessionReviewTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = SharedKernel.StudyDay.Of(DateTime.UtcNow);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A58 and A59
    [Fact]
    public async Task Review_HasAllThreeSources_AndStaysTheSame()
    {
        var user = new User(service);
        var (known, faded) = (user.AddTopic(), user.AddTopic("building", 70));
        var question = Guid.NewGuid();
        service.Flashcards.Set(user.Token, known, 1);
        service.Assessment.SetMistakes(user.Token, user.Goal, new AssessmentStub.StubMistake(question, known));
        service.LearningEngine.SetDecayed(user.Token, user.Goal, faded);

        var session = await user.StartAsync("review");

        Assert.Equal(1, session.Review!.Cards!.Limit);
        Assert.Equal([known], session.Review.Cards.TopicIds);
        Assert.Equal([question], session.Review.QuestionIds);
        Assert.Equal([new Refresh(faded, 2)], session.Review.Refresh);
        Assert.Empty(session.Review.Missing);
        AssertSame(session.Review, (await user.GetAsync<Session>($"/sessions/{session.Id}")).Review);
        AssertSame(session.Review, (await user.GetAsync<Session>("/sessions/active")).Review);
    }

    [Fact]
    public async Task FilledReview_IsTheFirstStep()
    {
        var user = new User(service);
        service.Flashcards.Set(user.Token, user.AddTopic(), 5);

        var session = await user.StartAsync("review");

        Assert.NotNull(session.Review!.Cards);
        Assert.Equal([new Step("review", false, null), new Step("quiz", false, 5)], session.Steps);
        Assert.Equal(session.Steps, (await user.GetAsync<Session>($"/sessions/{session.Id}")).Steps);
        Assert.Equal(session.Steps, (await user.GetAsync<Session>("/sessions/active")).Steps);
    }

    // A60, first user
    [Fact]
    public async Task NothingToReview_IsAnEmptyReview_WithoutANote()
    {
        var user = new User(service);
        user.AddTopic();

        var session = await user.StartAsync("review");
        var review = session.Review!;

        Assert.True(session.Steps[0].Empty);
        Assert.Null(review.Cards);
        Assert.Empty(review.QuestionIds);
        Assert.Empty(review.Refresh);
        Assert.Empty(review.Missing);
    }

    // A60, second user
    [Theory]
    [InlineData("/cards/due", "cards", false)]
    [InlineData("/cards/due", "cards", true)]
    [InlineData("/answers/mistakes", "mistakes", false)]
    [InlineData("/answers/mistakes", "mistakes", true)]
    [InlineData("/mastery/decayed", "decayed", false)]
    [InlineData("/mastery/decayed", "decayed", true)]
    public async Task SourceDownOrSlow_IsNamed_AndTheOthersAreThere(string path, string name, bool slow)
    {
        var user = new User(service);
        var topic = user.AddTopic();
        service.Flashcards.Set(user.Token, topic, 1);
        service.Assessment.SetMistakes(user.Token, user.Goal, new AssessmentStub.StubMistake(Guid.NewGuid(), topic));
        service.LearningEngine.SetDecayed(user.Token, user.Goal, topic);
        var block = await user.BlockAsync("review");
        if (slow)
        {
            service.Calls.Hang(user.Token, path);
        }
        else
        {
            service.Calls.Refuse(user.Token, path);
        }

        var watch = Stopwatch.StartNew();
        var review = (await user.StartAsync(block)).Review!;

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Assert.Equal([name], review.Missing);
        Assert.Equal(
            (name != "cards", name != "mistakes", name != "decayed"),
            (review.Cards is not null, review.QuestionIds.Count == 1, review.Refresh.Count == 1));
    }

    [Fact]
    public async Task Start_HasAtMostThreeCallsOpenAtOnce()
    {
        var user = new User(service);
        user.AddTopic();
        service.Calls.Linger(user.Token);
        var block = await user.BlockAsync("review");
        var before = service.Calls.Total(user.Token);

        await user.StartAsync(block);

        Assert.Equal((5, 3), (service.Calls.Total(user.Token) - before, service.Calls.MostAtOnce(user.Token)));
    }

    // /cards/today can ask Planning for the daily budget, the two would go round in a circle
    [Fact]
    public async Task Planning_NeverAsksForTodaysCards_ThatWouldAskItBack()
    {
        var user = new User(service);
        service.Flashcards.Set(user.Token, user.AddTopic(), 5);

        await user.StartAsync("review");
        await user.GetAsync<Plan>("/plan/week");

        Assert.All(service.Flashcards.RequestsWith(user.Token), path => Assert.Equal(FlashcardsStub.DuePath, path));
        Assert.Equal(2, service.Flashcards.RequestsWith(user.Token).Count);
    }

    [Fact]
    public async Task Result_DoesNotAskFlashcards()
    {
        var user = new User(service);
        user.AddTopic();
        var session = await user.StartAsync("review");
        await user.PostAsync($"/sessions/{session.Id}/abort", new { });
        var asked = service.Flashcards.RequestsWith(user.Token).Count;

        await user.GetAsync<object>($"/sessions/{session.Id}/result");

        Assert.Equal(asked, service.Flashcards.RequestsWith(user.Token).Count);
    }

    [Fact]
    public async Task TwoGoals_EachReviewHasItsOwn()
    {
        var user = new User(service);
        var second = user.AddGoal("Mathe", Today.AddDays(5));
        var topics = new Dictionary<Guid, Guid> { [user.Goal] = user.AddTopic(), [second] = user.AddTopic(goal: second) };
        foreach (var topic in topics.Values)
        {
            service.Flashcards.Set(user.Token, topic, 3);
        }

        foreach (var block in (await user.GetAsync<Plan>("/plan/today")).Blocks.Where(block => block.Kind == "review"))
        {
            var session = await user.StartAsync(block);
            Assert.Equal([topics[block.LearningGoalId]], session.Review!.Cards!.TopicIds);
            await user.PostAsync($"/sessions/{session.Id}/abort", new { });
            topics.Remove(block.LearningGoalId);
        }

        Assert.Empty(topics);
    }

    [Fact]
    public async Task StartedAgain_KeepsTheReview()
    {
        var user = new User(service);
        var topic = user.AddTopic();
        service.Flashcards.Set(user.Token, topic, 3);
        var block = await user.BlockAsync("review");
        var first = await user.StartAsync(block);
        var aborted = await user.PostAsync($"/sessions/{first.Id}/abort", new { });
        service.Flashcards.Set(user.Token, topic, 9);

        var again = await user.StartAsync(block);

        Assert.NotEqual(first.Id, again.Id);
        AssertSame(first.Review!, aborted.Review);
        Assert.Equal([first.Id], first.Review!.Cards!.SessionIds);
        AssertSame(first.Review with { Cards = first.Review.Cards with { SessionIds = [first.Id, again.Id] } }, again.Review);
    }

    // #459: the learn block took the review of the day
    [Fact]
    public async Task ReviewedInTheLearnBlock_IsEmptyInTheReviewBlock()
    {
        var user = new User(service);
        service.Flashcards.Set(user.Token, user.AddTopic(), 50);
        var learned = await user.StartAsync("learn");
        await user.PostAsync($"/sessions/{learned.Id}/advance", new { step = 1 });
        await user.PostAsync($"/sessions/{learned.Id}/abort", new { });

        var review = (await user.StartAsync("review")).Review!;

        Assert.NotNull(learned.Review!.Cards);
        Assert.Null(review.Cards);
        Assert.Empty(review.Missing);
    }

    [Fact]
    public async Task SourceIsBack_ComesWithTheNextTry()
    {
        var user = new User(service);
        var topic = user.AddTopic();
        var question = Guid.NewGuid();
        service.Flashcards.Set(user.Token, topic, 2);
        service.Assessment.SetMistakes(user.Token, user.Goal, new AssessmentStub.StubMistake(question, topic));
        var block = await user.BlockAsync("review");
        service.Calls.Refuse(user.Token, FlashcardsStub.DuePath);
        var session = await user.StartAsync(block);

        var stillDown = await user.PostAsync($"/sessions/{session.Id}/review", new { });
        service.Calls.Allow(user.Token, FlashcardsStub.DuePath);
        var renewed = await user.PostAsync($"/sessions/{session.Id}/review", new { });

        Assert.Equal(["cards"], session.Review!.Missing);
        AssertSame(session.Review, stillDown.Review);
        Assert.Equal((session.Id, 2), (renewed.Id, renewed.Review!.Cards!.Limit));
        Assert.Equal([question], renewed.Review.QuestionIds);
        Assert.Empty(renewed.Review.Missing);
        AssertSame(renewed.Review, (await user.GetAsync<Session>($"/sessions/{session.Id}")).Review);
    }

    [Fact]
    public async Task PastTheReview_IsNotPutTogetherAgain()
    {
        var user = new User(service);
        service.Flashcards.Set(user.Token, user.AddTopic(), 2);
        var block = await user.BlockAsync("review");
        service.Calls.Refuse(user.Token, FlashcardsStub.DuePath);
        var session = await user.StartAsync(block);
        await user.PostAsync($"/sessions/{session.Id}/advance", new { step = 1 });
        service.Calls.Allow(user.Token, FlashcardsStub.DuePath);

        Assert.Equal((HttpStatusCode.Conflict, "reviewPassed"), await user.TryRenewAsync(session.Id));
        await user.PostAsync($"/sessions/{session.Id}/abort", new { });
        Assert.Equal((HttpStatusCode.Conflict, null), await user.TryRenewAsync(session.Id));

        Assert.Null((await user.GetAsync<Session>($"/sessions/{session.Id}")).Review!.Cards);
    }

    [Fact]
    public async Task Plan_NamesTheCardsAReviewCanTake()
    {
        var user = new User(service);
        service.Flashcards.Set(user.Token, user.AddTopic(), 6, unseen: 4);
        service.Flashcards.Set(user.Token, user.AddTopic("new", 0), 8, unseen: 8);
        service.Flashcards.SetNewCardsLeft(user.Token, 3);

        var plan = await user.GetAsync<Plan>("/plan/today");
        service.Calls.Refuse(user.Token, FlashcardsStub.DuePath);
        var without = await user.GetAsync<Plan>("/plan/today");

        Assert.Equal((2 + 3, true), (plan.DueCards, plan.CardsAvailable));
        Assert.Equal((null, false), (without.DueCards, without.CardsAvailable));
        Assert.Equal(plan.Blocks, without.Blocks);
    }

    // A63: Jetzt lernen has the due cards in the next block and in the bonus review
    [Fact]
    public async Task LearnNow_TakesTheDueCards_WithAnOpenBlockAndOnceThePlanIsDone()
    {
        var (open, finished) = (new User(service), new User(service));
        var openTopic = open.AddTopic("weakness", 20);
        service.Flashcards.Set(open.Token, openTopic, 3);
        var (weakest, stronger) = (finished.AddTopic("weakness", 20), finished.AddTopic("building", 60));
        service.Flashcards.Set(finished.Token, stronger, 3);

        var next = (await open.GetAsync<Plan>("/plan/today")).NextBlockId;
        var session = await open.PostAsync("/sessions", new { blockId = next }, HttpStatusCode.Created);
        for (var blocks = 0; (await finished.GetAsync<Plan>("/plan/today")).NextBlockId is { } blockId; blocks++)
        {
            Assert.True(blocks < 20, "The plan never ends.");
            var running = await finished.PostAsync("/sessions", new { blockId }, HttpStatusCode.Created);
            await finished.PostAsync($"/sessions/{running.Id}/complete", new { });
        }

        var bonus = await finished.PostAsync("/sessions/bonus", new { }, HttpStatusCode.Created);

        Assert.False(session.Bonus);
        Assert.Equal("review", session.Steps[0].Kind);
        Assert.Equal(3, session.Review!.Cards!.Limit);
        Assert.Equal([openTopic], session.Review.Cards.TopicIds);
        Assert.True(bonus.Bonus);
        Assert.Equal(weakest, bonus.TopicId);
        Assert.Equal(["review", "quiz"], bonus.Steps.Select(step => step.Kind));
        Assert.Equal(3, bonus.Review!.Cards!.Limit);
        Assert.Equal([stronger], bonus.Review.Cards.TopicIds);
    }

    private static void AssertSame(Review expected, Review? actual) => Assert.Equivalent(expected, actual, strict: true);

    private sealed class User
    {
        private readonly ServiceFactory service;
        private readonly string name = $"alice-{Guid.NewGuid():N}";

        public User(ServiceFactory service)
        {
            this.service = service;
            Token = TestTokens.Create(name);
            Goal = LearningGoal.DefaultIdFor(name);
        }

        public string Token { get; }

        public Guid Goal { get; }

        public Guid AddGoal(string title, DateOnly exam)
        {
            var fields = new LearningGoalFields(
                LearningGoalKind.ExamPreparation, title, null, exam, null, LearningGoalFields.DefaultOutputLanguage, null);
            var goal = LearningGoal.Create(Guid.NewGuid(), name, fields, DateTime.UtcNow);
            Save(db => db.LearningGoals.Add(goal));
            return goal.Id;
        }

        public Guid AddTopic(string state = "building", int mastery = 30, Guid? goal = null)
        {
            var topic = Guid.NewGuid();
            Save(db => db.KnownTopics.Add(KnownTopic.Create(name, topic, goal ?? Goal, hidden: false)));
            service.Assessment.Set(Token, topic);
            service.LearningEngine.Set(Token, topic, mastery, state);
            return topic;
        }

        public async Task<PlannedBlock> BlockAsync(string kind) =>
            (await GetAsync<Plan>("/plan/today")).Blocks.First(block => block.Kind == kind);

        public async Task<Session> StartAsync(string kind) => await StartAsync(await BlockAsync(kind));

        public Task<Session> StartAsync(PlannedBlock block) => PostAsync("/sessions", new { blockId = block.Id }, HttpStatusCode.Created);

        public async Task<Session> PostAsync(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var client = Client();
            using var response = await client.PostAsJsonAsync(path, body, Cancel);
            Assert.Equal(expected, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<Session>(Cancel))!;
        }

        public async Task<(HttpStatusCode Status, string? Code)> TryRenewAsync(Guid session)
        {
            using var client = Client();
            using var response = await client.PostAsync($"/sessions/{session}/review", null, Cancel);
            return (response.StatusCode, (await response.Content.ReadFromJsonAsync<Problem>(Cancel))!.Code);
        }

        public async Task<T> GetAsync<T>(string path)
        {
            using var client = Client();
            using var response = await client.GetAsync(path, Cancel);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<T>(Cancel))!;
        }

        private HttpClient Client()
        {
            var client = service.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            return client;
        }

        private void Save(Action<PlanningDbContext> change)
        {
            using var scope = service.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            change(db);
            db.SaveChanges();
        }
    }

    private sealed record Plan(List<PlannedBlock> Blocks, int? DueCards = null, bool CardsAvailable = false, Guid? NextBlockId = null);

    private sealed record PlannedBlock(Guid Id, string Kind, Guid LearningGoalId, int Minutes);

    private sealed record Session(Guid Id, List<Step> Steps, Review? Review, Guid TopicId, bool Bonus);

    private sealed record Step(string Kind, bool Empty, int? Questions);

    private sealed record Review(CardsToTake? Cards, List<Guid> QuestionIds, List<Refresh> Refresh, List<string> Missing);

    private sealed record CardsToTake(int Limit, List<Guid> TopicIds, List<Guid> SessionIds);

    private sealed record Problem(string? Code);

    private sealed record Refresh(Guid TopicId, int Count);
}