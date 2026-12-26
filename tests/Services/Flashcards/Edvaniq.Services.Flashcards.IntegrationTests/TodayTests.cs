using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #442: GET /cards/today. A minute is two cards. Tests share the clock, it only goes forward.
public sealed class TodayTests(ReviewFactory service) : IClassFixture<ReviewFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private DateTime Now => service.Time.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task Backlog_FillsTheBudget_LongestOverdueFirst_ThenTheWeakerTopic()
    {
        var (weak, strong) = (Topic(), Topic());
        service.LearningEngine.Set(_alice, (weak.TopicId, 20), (strong.TopicId, 90));
        service.Planning.SetBudget(_alice, _ => 2);
        var (older, sameWeak, sameStrong) = (Overdue(strong, 9), Overdue(weak, 5), Overdue(strong, 5));
        var (younger, fresh) = (Overdue(weak, 1), NewCard(weak));
        await StoreAsync(weak, strong, older, sameWeak, sameStrong, younger, Overdue(weak, 0), fresh);

        var today = await TodayAsync();

        Assert.Equal([older.Id, sameWeak.Id, sameStrong.Id, younger.Id], today.Cards.Select(card => card.Id));
        Assert.Equal((2, false, true), (today.RemainingDue, today.NewCardLimitReached, today.MasteryAvailable));
        Assert.Equal(6, await DueAsync());
    }

    [Fact]
    public async Task Budget_IsTheOneOfTheStudyDaysWeekday()
    {
        var topic = Topic();
        var weekday = StudyDay.Of(Now).DayOfWeek;
        service.Planning.SetBudget(_alice, day => day == weekday ? 1 : 30);
        await StoreAsync(topic, Overdue(topic, 3), Overdue(topic, 2), Overdue(topic, 1));

        Assert.Equal(2, (await TodayAsync()).Cards.Count);
    }

    // Again comes back the same day, but the card is new only once.
    [Fact]
    public async Task NewCards_StopAtTheDailyLimit_AndAgainCountsOnce()
    {
        var topic = Topic();
        var cards = Enumerable.Range(0, DailyCards.NewCardsPerDay + 2).Select(minute => NewCard(topic, minute)).ToList();
        await StoreAsync([topic, .. cards]);

        var before = await TodayAsync();
        Assert.Equal(cards.Take(DailyCards.NewCardsPerDay).Select(card => card.Id), before.Cards.Select(card => card.Id));
        Assert.Equal((2, true), (before.RemainingDue, before.NewCardLimitReached));

        await ReviewAsync(cards[0], 1, "again");
        await ReviewAsync(cards[0], 2, "again");

        var after = await TodayAsync();
        Assert.Equal(before.Cards.Select(card => card.Id), after.Cards.Select(card => card.Id));
        Assert.Equal((2, true), (after.RemainingDue, after.NewCardLimitReached));
    }

    [Fact]
    public async Task UsedUpBudget_GivesNoCards_AndTheyStayDue()
    {
        var topic = Topic();
        service.Planning.SetBudget(_alice, _ => 1);
        var cards = new[] { NewCard(topic), NewCard(topic, 1), NewCard(topic, 2) };
        await StoreAsync([topic, .. cards]);
        await ReviewAsync(cards[0], 1, "easy");
        await ReviewAsync(cards[1], 1, "easy");

        var today = await TodayAsync();

        Assert.Empty(today.Cards);
        Assert.Equal(1, today.RemainingDue);

        // Not suggested, but nobody stops the user.
        await ReviewAsync(cards[2], 1, "easy");
    }

    [Fact]
    public async Task ReviewAtOneMinuteToFour_CountsForTheDayBefore()
    {
        var topic = Topic();
        service.Planning.SetBudget(_alice, _ => 1);
        var cards = Enumerable.Range(0, 4).Select(minute => NewCard(topic, minute)).ToList();
        await StoreAsync([topic, .. cards]);
        service.Time.Advance(StudyDay.NextStartUtc(Now) - Now - TimeSpan.FromMinutes(1));
        await ReviewAsync(cards[0], 1, "easy");
        Assert.Equal([cards[1].Id], (await TodayAsync()).Cards.Select(card => card.Id));

        service.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal([cards[1].Id, cards[2].Id], (await TodayAsync()).Cards.Select(card => card.Id));
    }

    // Planning passes what is left for its block, so nothing comes off and nobody asks back.
    [Fact]
    public async Task GivenMinutes_ReplaceTheBudget_ButNotTheLimitOfNewCards()
    {
        var topic = Topic();
        var cards = Enumerable.Range(0, DailyCards.NewCardsPerDay + 2).Select(minute => NewCard(topic, minute)).ToList();
        await StoreAsync([topic, .. cards]);
        await ReviewAsync(cards[0], 1, "easy");
        await ReviewAsync(cards[1], 1, "easy");

        Assert.Equal([cards[2].Id, cards[3].Id], (await TodayAsync("?minutes=1")).Cards.Select(card => card.Id));
        var whole = await TodayAsync($"?minutes={DailyCards.MaxMinutes}");

        Assert.Equal((DailyCards.NewCardsPerDay - 2, true), (whole.Cards.Count, whole.NewCardLimitReached));
        Assert.DoesNotContain(service.Planning.Requests, request => request.User == _alice && request.Path == "/daily-budget");
    }

    [Fact]
    public async Task Topics_NarrowTheCards_AndMatchTheCountOfDueCards()
    {
        var (first, second, other) = (Topic(), Topic(), Topic());
        var (suspended, flagged) = (Overdue(first, 9), Overdue(first, 9));
        suspended.SetSuspended(true);
        flagged.Flag(Now);
        var fresh = Enumerable.Range(0, DailyCards.NewCardsPerDay + 3).Select(minute => NewCard(first, minute)).ToList();
        await StoreAsync([first, second, other, suspended, flagged, Overdue(first, 2), Overdue(second, 4), Overdue(other, 6), NewCard(other), .. fresh]);

        foreach (var topics in new Guid[][] { [first.TopicId], [first.TopicId, second.TopicId], [other.TopicId], [Guid.NewGuid()], [] })
        {
            foreach (var limit in new[] { 1, 5, DailyCards.MaxLimit })
            {
                var today = await TodayAsync($"?limit={limit}{string.Concat(topics.Select(topic => $"&topicId={topic}"))}");

                Assert.Equal(await DueAsync(topics), today.Cards.Count + today.RemainingDue);
                Assert.True(today.Cards.Count <= limit);
                Assert.All(today.Cards, card => Assert.True(topics.Length == 0 || topics.Contains(card.TopicId)));
                Assert.DoesNotContain(today.Cards, card => card.Id == suspended.Id || card.Id == flagged.Id);
            }
        }
    }

    [Fact]
    public async Task Limit_KeepsTheOrder_AndDropsRatedCards_WithoutAskingForTheBudget()
    {
        var topic = Topic();
        service.Planning.SetBudget(_alice, _ => 1);
        var cards = new[] { Overdue(topic, 5), Overdue(topic, 3), Overdue(topic, 1), NewCard(topic) };
        await StoreAsync([topic, .. cards]);

        Assert.Equal(cards.Take(3).Select(card => card.Id), (await TodayAsync("?limit=3")).Cards.Select(card => card.Id));
        Assert.Equal(cards.Take(2).Select(card => card.Id), (await TodayAsync("?limit=3&minutes=1")).Cards.Select(card => card.Id));
        await ReviewAsync(cards[0], 2, "good");
        await ReviewAsync(cards[1], 2, "good");

        Assert.Equal(cards.Skip(2).Select(card => card.Id), (await TodayAsync("?limit=3")).Cards.Select(card => card.Id));
        Assert.DoesNotContain(service.Planning.Requests, request => request.User == _alice && request.Path == "/daily-budget");
    }

    // #459: no other due cards move up, "again" is still to do
    [Fact]
    public async Task RatedInTheSession_ComesOffTheLimit_ButNotAgain()
    {
        var topic = Topic();
        var (before, now) = (Guid.NewGuid(), Guid.NewGuid());
        var cards = Enumerable.Range(1, 9).Select(days => Overdue(topic, 20 - days)).ToList();
        await StoreAsync([topic, .. cards]);
        var query = $"?limit=5&sessionId={before}&sessionId={now}";
        Assert.Equal(cards.Take(5).Select(card => card.Id), (await TodayAsync(query)).Cards.Select(card => card.Id));

        await ReviewAsync(cards[0], 2, "good", before);
        await ReviewAsync(cards[1], 2, "again", before);
        await ReviewAsync(cards[1], 3, "good", now);
        await ReviewAsync(cards[2], 2, "again", now);
        await ReviewAsync(cards[8], 2, "good");

        var rest = await TodayAsync(query);
        Assert.Equal([cards[2].Id, cards[3].Id, cards[4].Id], rest.Cards.Select(card => card.Id));
        Assert.Equal(await DueAsync(), rest.Cards.Count + rest.RemainingDue);
        Assert.Equal(5, (await TodayAsync($"?limit=5&sessionId={Guid.NewGuid()}")).Cards.Count);
    }

    [Fact]
    public async Task EverythingRatedInTheSession_LeavesNothing()
    {
        var topic = Topic();
        var session = Guid.NewGuid();
        var cards = new[] { Overdue(topic, 5), Overdue(topic, 3), Overdue(topic, 1) };
        await StoreAsync([topic, .. cards]);
        await ReviewAsync(cards[0], 2, "good", session);
        await ReviewAsync(cards[1], 2, "good", session);

        foreach (var limit in new[] { 1, 2 })
        {
            var rest = await TodayAsync($"?limit={limit}&sessionId={session}");
            Assert.Equal((0, 1), (rest.Cards.Count, rest.RemainingDue));
        }
    }

    // The ids are unchecked, but only the user's own ratings count.
    [Fact]
    public async Task ForeignSession_CountsNothing()
    {
        var session = Guid.NewGuid();
        var topic = Topic();
        var cards = new[] { Overdue(topic, 5), Overdue(topic, 3) };
        await StoreAsync([topic, .. cards]);
        await ReviewAsync(cards[0], 2, "good", session);
        var bob = $"bob-{Guid.NewGuid():N}";
        var bobsTopic = KnownTopic.Create(bob, Guid.NewGuid(), Guid.NewGuid(), hidden: false, Seed.Now);
        await StoreAsync(bobsTopic, Card.Create(Guid.NewGuid(), bob, bobsTopic.TopicId, "Frage", "Antwort", Seed.Now));

        using var client = Client(bob);
        var today = await client.GetFromJsonAsync<TodayBody>($"/cards/today?limit=1&sessionId={session}", Cancel);

        Assert.Single(today!.Cards);
        Assert.Empty((await TodayAsync($"?limit=1&sessionId={session}")).Cards);
    }

    [Fact]
    public async Task Sessions_DoNotLiftTheLimitOfNewCards()
    {
        var topic = Topic();
        var session = Guid.NewGuid();
        var cards = Enumerable.Range(0, DailyCards.NewCardsPerDay + 5).Select(minute => NewCard(topic, minute)).ToList();
        await StoreAsync([topic, .. cards]);
        await ReviewAsync(cards[0], 1, "easy", session);
        await ReviewAsync(cards[1], 1, "easy", session);

        var many = await TodayAsync($"?limit={DailyCards.MaxLimit}&sessionId={session}");
        var few = await TodayAsync($"?limit=5&sessionId={session}");

        Assert.Equal((DailyCards.NewCardsPerDay - 2, true), (many.Cards.Count, many.NewCardLimitReached));
        Assert.Equal((3, false), (few.Cards.Count, few.NewCardLimitReached));
    }

    [Fact]
    public async Task TooManySessions_AreRejected()
    {
        using var client = Client();
        static string Query(int count) => string.Join('&', Enumerable.Range(0, count).Select(_ => $"sessionId={Guid.NewGuid()}"));
        using var most = await client.GetAsync($"/cards/today?limit=1&{Query(DailyCards.MaxSessions)}", Cancel);
        using var tooMany = await client.GetAsync($"/cards/today?limit=1&{Query(DailyCards.MaxSessions + 1)}", Cancel);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (most.StatusCode, tooMany.StatusCode));
    }

    [Theory]
    [InlineData("?minutes=5")]
    [InlineData("?limit=5")]
    [InlineData("?minutes=5&limit=5")]
    public async Task MinutesOrLimit_NeverAskForTheBudget_AndWithATopicNotForTheGoalsEither(string query)
    {
        var topic = Topic();
        await StoreAsync(topic, Overdue(topic, 1), NewCard(topic));

        Assert.Equal(2, (await TodayAsync($"{query}&topicId={topic.TopicId}")).Cards.Count);
        Assert.DoesNotContain(service.Planning.Requests, request => request.User == _alice);

        Assert.Equal(2, (await TodayAsync(query)).Cards.Count);
        Assert.Equal(["/learning-goals/completed"], service.Planning.Requests.Where(request => request.User == _alice).Select(request => request.Path));
    }

    // #449
    [Theory]
    [InlineData("")]
    [InlineData("?limit=2")]
    [InlineData("?minutes=1")]
    public async Task CardsOfACompletedGoal_AreLeftOut_AndTakeNoRoom(string query)
    {
        var (over, running) = (Topic(), Topic());
        service.Planning.SetBudget(_alice, _ => 1);
        service.Planning.SetCompleted(_alice, over.LearningGoalId);
        var (older, younger) = (Overdue(running, 2), Overdue(running, 1));
        await StoreAsync(over, running, Overdue(over, 9), Overdue(over, 8), NewCard(over), older, younger, NewCard(running, 1));

        var today = await TodayAsync(query);

        Assert.Equal([older.Id, younger.Id], today.Cards.Select(card => card.Id));
        Assert.Equal((1, false), (today.RemainingDue, today.NewCardLimitReached));
    }

    [Fact]
    public async Task NewCardsOfACompletedGoal_DoNotUseUpTheDailyLimit()
    {
        var (over, running) = (Topic(), Topic());
        service.Planning.SetCompleted(_alice, over.LearningGoalId);
        var fresh = NewCard(running, DailyCards.NewCardsPerDay);
        await StoreAsync([over, running, fresh, .. Enumerable.Range(0, DailyCards.NewCardsPerDay).Select(minute => NewCard(over, minute))]);

        var today = await TodayAsync();

        Assert.Equal([fresh.Id], today.Cards.Select(card => card.Id));
        Assert.Equal((0, false), (today.RemainingDue, today.NewCardLimitReached));
    }

    [Fact]
    public async Task TopicOfACompletedGoal_CanStillBeLearned()
    {
        var over = Topic();
        service.Planning.SetCompleted(_alice, over.LearningGoalId);
        var card = Overdue(over, 3);
        await StoreAsync(over, card);

        Assert.Equal([card.Id], (await TodayAsync($"?topicId={over.TopicId}")).Cards.Select(shown => shown.Id));
        Assert.Empty((await TodayAsync()).Cards);
    }

    [Fact]
    public async Task ReopenedGoal_BringsItsCardsBack_WithTheirHistory()
    {
        var topic = Topic();
        var card = Overdue(topic, 4);
        await StoreAsync(topic, card);
        var before = Assert.Single((await TodayAsync()).Cards);
        service.Planning.SetCompleted(_alice, topic.LearningGoalId);
        Assert.Empty((await TodayAsync()).Cards);

        service.Planning.SetCompleted(_alice);

        Assert.Equal(before, Assert.Single((await TodayAsync()).Cards));
        Assert.Equal((card.Id, card.DueOn, 2), (before.Id, before.DueOn, before.NextReviewNumber));
    }

    [Fact]
    public async Task TooManyTopics_AreRejected()
    {
        using var client = Client();
        static string Query(int count) => string.Join('&', Enumerable.Range(0, count).Select(_ => $"topicId={Guid.NewGuid()}"));
        using var most = await client.GetAsync($"/cards/today?limit=1&{Query(DailyCards.MaxTopics)}", Cancel);
        using var tooMany = await client.GetAsync($"/cards/today?limit=1&{Query(DailyCards.MaxTopics + 1)}", Cancel);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (most.StatusCode, tooMany.StatusCode));
        Assert.Contains("Gib höchstens 100 Themen an.", (await tooMany.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors")
            .GetProperty("topicId").EnumerateArray().Select(error => error.GetString()));
    }

    // #460: Home shows no more new cards than today hands out.
    [Fact]
    public async Task NewCardsLeft_GoesDownWithEachNewCard_AndIsFullTheNextStudyDay()
    {
        var topic = Topic();
        var cards = Enumerable.Range(0, (2 * DailyCards.NewCardsPerDay) + 1).Select(minute => NewCard(topic, minute)).ToList();
        await StoreAsync([topic, .. cards]);
        Assert.Equal((DailyCards.NewCardsPerDay, DailyCards.NewCardsPerDay), await NewCardsAsync());

        await ReviewAsync(cards[0], 1, "easy");
        Assert.Equal((DailyCards.NewCardsPerDay - 1, DailyCards.NewCardsPerDay - 1), await NewCardsAsync());

        foreach (var card in cards.Skip(1).Take(DailyCards.NewCardsPerDay))
        {
            await ReviewAsync(card, 1, "easy");
        }

        Assert.Equal((0, 0), await NewCardsAsync());

        service.Time.Advance(StudyDay.NextStartUtc(Now) - Now);
        Assert.Equal((DailyCards.NewCardsPerDay, DailyCards.NewCardsPerDay), await NewCardsAsync());
    }

    // The learning view shows the card without asking again.
    [Fact]
    public async Task Card_BringsEverythingTheLearningViewShows()
    {
        var topic = Topic();
        var source = new CardSource(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-1");
        var card = Card.CreateMistake(_alice, topic.TopicId, Guid.NewGuid(), "Was spaltet Licht?", "Wasser", "Es ist die Lichtreaktion.", source, Seed.Now);
        await StoreAsync(topic, card);

        using var client = Client();
        var body = await client.GetFromJsonAsync<JsonElement>($"/cards/today?topicId={topic.TopicId}&limit=1", Cancel);

        var shown = body.GetProperty("cards").EnumerateArray().Single();
        Assert.Equal(
            ("Was spaltet Licht?", "Wasser", "Es ist die Lichtreaktion.", 1),
            (shown.GetProperty("front").GetString(), shown.GetProperty("back").GetString(), shown.GetProperty("explanation").GetString(),
                shown.GetProperty("nextReviewNumber").GetInt32()));
        Assert.Equal(
            (source.DocumentId, source.SectionId),
            (shown.GetProperty("source").GetProperty("documentId").GetGuid(), shown.GetProperty("source").GetProperty("sectionId").GetGuid()));
    }

    [Theory]
    [InlineData("minutes=0")]
    [InlineData("minutes=-1")]
    [InlineData("minutes=721")]
    [InlineData("minutes=viele")]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    [InlineData("topicId=optik")]
    [InlineData("sessionId=heute")]
    public async Task InvalidQuery_IsRejected(string query)
    {
        using var client = Client();
        using var response = await client.GetAsync($"/cards/today?{query}", Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task WithoutLearningEngine_OnlyTheDueDaySorts()
    {
        var topic = Topic();
        service.LearningEngine.Down(_alice, HttpStatusCode.ServiceUnavailable);
        var (older, younger) = (Overdue(topic, 5), Overdue(topic, 2));
        await StoreAsync(topic, younger, older);
        var logged = Warnings("LearningEngine could not be asked");

        var today = await TodayAsync();

        Assert.Equal([older.Id, younger.Id], today.Cards.Select(card => card.Id));
        Assert.False(today.MasteryAvailable);
        Assert.Equal(logged + 1, Warnings("LearningEngine could not be asked"));
    }

    [Fact]
    public async Task WithoutPlanning_CardsOfACompletedGoalComeToo()
    {
        var topic = Topic();
        service.Planning.SetCompleted(_alice, topic.LearningGoalId);
        service.Planning.Down(_alice, HttpStatusCode.InternalServerError);
        await StoreAsync(topic, Overdue(topic, 1));
        var logged = Warnings("Planning could not be asked for the completed goals");

        Assert.Single((await TodayAsync()).Cards);

        Assert.Equal(logged + 1, Warnings("Planning could not be asked for the completed goals"));
    }

    [Fact]
    public async Task WithoutPlanning_HalfAnHourIsAssumed()
    {
        var topic = Topic();
        service.Planning.SetBudget(_alice, _ => 1);
        service.Planning.Down(_alice, HttpStatusCode.InternalServerError);
        await StoreAsync([topic, .. Enumerable.Range(0, 61).Select(_ => Overdue(topic, 1))]);
        var logged = Warnings("Planning could not be asked for the daily budget");

        var today = await TodayAsync();

        Assert.Equal((60, 1), (today.Cards.Count, today.RemainingDue));
        Assert.Equal(logged + 1, Warnings("Planning could not be asked for the daily budget"));
    }

    // Two seconds each with their retries, one after the other would take four.
    [Fact]
    public async Task BothHanging_CostTwoSeconds_AndTheListStillComes()
    {
        var topic = Topic();
        service.Planning.Hang(_alice);
        service.LearningEngine.Hang(_alice);
        await StoreAsync(topic, Overdue(topic, 1));
        await DueAsync();
        var watch = Stopwatch.StartNew();

        var today = await TodayAsync();

        Assert.InRange(watch.Elapsed, PlanningExamDates.TotalTimeout - TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(3.5));
        Assert.Single(today.Cards);
        Assert.False(today.MasteryAvailable);
    }

    private KnownTopic Topic() => KnownTopic.Create(_alice, Guid.NewGuid(), Guid.NewGuid(), hidden: false, Seed.Now);

    private Card NewCard(KnownTopic topic, int minute = 0) =>
        Card.Create(Guid.NewGuid(), _alice, topic.TopicId, "Frage", "Antwort", Seed.Now.AddMinutes(minute));

    // Again, so it was due the same day.
    private Card Overdue(KnownTopic topic, int days)
    {
        var card = NewCard(topic);
        card.Review(CardRating.Again, Now.AddDays(-days));
        return card;
    }

    private async Task StoreAsync(params object[] entities)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task ReviewAsync(Card card, int number, string rating, Guid? sessionId = null)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync($"/cards/{card.Id}/reviews", new { number, rating, responseTimeMs = 0, sessionId }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<TodayBody> TodayAsync(string query = "")
    {
        using var client = Client();
        return (await client.GetFromJsonAsync<TodayBody>($"/cards/today{query}", Cancel))!;
    }

    private async Task<int> DueAsync(params Guid[] topics)
    {
        using var client = Client();
        var body = await client.GetFromJsonAsync<JsonElement>("/cards/due", Cancel);
        return body.GetProperty("topics").EnumerateArray()
            .Where(topic => topics.Length == 0 || topics.Contains(topic.GetProperty("topicId").GetGuid()))
            .Sum(topic => topic.GetProperty("dueCards").GetInt32());
    }

    // What GET /cards/due allows and what today hands out.
    private async Task<(int Left, int Handed)> NewCardsAsync()
    {
        using var client = Client();
        var due = await client.GetFromJsonAsync<JsonElement>("/cards/due", Cancel);
        var today = await TodayAsync($"?limit={DailyCards.MaxLimit}");
        return (due.GetProperty("newCardsLeft").GetInt32(), today.Cards.Count(card => card.DueOn is null));
    }

    private HttpClient Client(string? user = null)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user ?? _alice));
        return client;
    }

    private int Warnings(string start) => service.Logs.Entries.Count(entry => entry.Message.StartsWith(start, StringComparison.Ordinal));

    private sealed record TodayBody(IReadOnlyList<CardBody> Cards, int RemainingDue, bool NewCardLimitReached, bool MasteryAvailable);

    private sealed record CardBody(Guid Id, Guid TopicId, DateOnly? DueOn, int NextReviewNumber);
}