using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

using static Edvaniq.EventFlowTests.FlowSteps;

using PlanningDomain = Edvaniq.Services.Planning.Domain;

namespace Edvaniq.EventFlowTests;

// #505: what the first day leaves behind comes back in the review of the second one.
[Collection(FlowCollection.Name)]
public sealed class SecondDayFlowTests(FlowServices services) : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FlowSteps steps = new(services);

    [Fact]
    public async Task DueCardsAndMistakes_FillTheReviewOfTheSecondDay_AndRaiseTheMastery()
    {
        var day = Today();
        try
        {
            await LearnTwoDaysAsync();
        }
        catch (Exception) when (Today() != day)
        {
            // 04:00 came in between, it won't a second time
            await LearnTwoDaysAsync();
        }
    }

    public void Dispose() => steps.Dispose();

    private async Task LearnTwoDaysAsync()
    {
        var user = $"second-{Guid.NewGuid():N}";
        var token = TestTokens.Create(user);
        using var planning = Client(services.Planning.CreateClient(), token);
        using var learningEngine = Client(services.LearningEngine.CreateClient(), token);
        using var assessment = Client(services.Assessment.CreateClient(), token);
        using var flashcards = Client(services.Flashcards.CreateClient(), token);

        var created = await SendAsync(planning, "/learning-goals", new { kind = "FreeLearning", name = "Biologie" }, HttpStatusCode.Created, Cancel);
        var goal = created.GetProperty("id").GetGuid();
        var topics = await steps.TopicsWithQuestionsAsync(token, user, goal);
        await WaitForAsync(() => Task.FromResult(CardsOf(user).Distinct().Count() == topics.Count), "A topic never got its cards.");

        // the first day introduces a topic, only then its new cards count
        var first = await PlanWithIdsAsync(planning, Cancel);
        Assert.DoesNotContain(first.Blocks, block => block.Kind == "review");
        await DueCardsAsync(planning, 0);
        var learn = first.Blocks.First(block => block.Kind == "learn");
        var topic = learn.TopicId;
        var introduction = await StartAsync(planning, learn.Id);
        await steps.AnswerCheckQuestionsRightAsync(token, topic, IdOf(introduction), Cancel);
        await FinishAsync(planning, introduction);
        await ResultAsync(planning, introduction);
        var generated = CardsOf(user).Count(of => of == topic);
        await DueCardsAsync(planning, generated);

        // a rated card waits for tomorrow, a mistake saved as a card adds one
        var rated = (await CardsTodayAsync(flashcards, $"?topicId={topic}&limit=1"))[0];
        Assert.Equal(Today().AddDays(1), await RateAsync(flashcards, rated, "hard"));
        await DueCardsAsync(planning, generated - 1);
        var (saved, savedQuestion) = await AnswerWrongAsync(assessment, topic);
        var (_, openQuestion) = await AnswerWrongAsync(assessment, topic);
        Assert.NotEqual(savedQuestion, openQuestion);
        var mistake = (await SendAsync(flashcards, "/cards/from-answer", new { answerId = saved }, HttpStatusCode.Created, Cancel)).GetProperty("card");
        Assert.Equal(("mistake", topic), (mistake.GetProperty("origin").GetString(), mistake.GetProperty("topicId").GetGuid()));
        await DueCardsAsync(planning, generated);
        await EverythingCountedAsync(user);

        DayBefore.Move(services, user);

        // the second day starts with the review, the card rated yesterday is due again
        var due = generated + 1;
        await DueCardsAsync(planning, due);
        var before = await PlanWithIdsAsync(planning, Cancel);
        var standingsBefore = await StandingsAsync(learningEngine, goal, Cancel);
        var block = before.Blocks.Single(entry => entry.Kind == "review");
        Assert.Equal((block.Id, topic), (before.NextBlockId, block.TopicId));
        var session = await StartAsync(planning, block.Id);
        var review = await ReviewAsync(planning, session);
        Assert.Equal(due, review.GetProperty("cards").GetProperty("limit").GetInt32());
        Assert.Equal([topic], review.GetProperty("cards").GetProperty("topicIds").EnumerateArray().Select(id => id.GetGuid()));

        // saved as a card, the mistake is no question any more
        Assert.Equal([openQuestion], review.GetProperty("questionIds").EnumerateArray().Select(id => id.GetGuid()));

        var ofReview = $"?topicId={topic}&limit={due}&sessionId={IdOf(session)}";
        var cards = await CardsTodayAsync(flashcards, ofReview);
        Assert.Equal(due, cards.Count);
        Assert.Contains(cards, card => IdOf(card) == IdOf(rated));
        Assert.Contains(cards, card => IdOf(card) == IdOf(mistake));
        foreach (var card in cards)
        {
            await RateAsync(flashcards, card, "good", IdOf(session));
        }

        Assert.Empty(await CardsTodayAsync(flashcards, ofReview));
        var asked = await SendAsync(
            assessment, "/quizzes/review", new { blockId = block.Id, questionIds = new[] { openQuestion } }, HttpStatusCode.OK, Cancel);
        var answered = await AnswerAllAsync(assessment, asked);
        var size = session.GetProperty("steps").EnumerateArray().Single(step => step.GetProperty("kind").GetString() == "quiz").GetProperty("questions").GetInt32();
        var quiz = await SendAsync(assessment, "/quizzes", new { topicId = topic, blockId = block.Id, size }, HttpStatusCode.OK, Cancel);
        answered += await AnswerAllAsync(assessment, quiz);
        await FinishAsync(planning, session);

        var result = await ResultAsync(planning, session);
        Assert.Equal("completed", result.GetProperty("outcome").GetString());
        Assert.Equal(
            (answered, answered, due),
            (result.GetProperty("answered").GetInt32(), result.GetProperty("correct").GetInt32(), result.GetProperty("cards").GetInt32()));

        // mastery and plan follow the review
        await EverythingCountedAsync(user);
        await DueCardsAsync(planning, 0);
        var standingsAfter = await StandingsAsync(learningEngine, goal, Cancel);
        Assert.True(
            standingsAfter[topic].Mastery > standingsBefore[topic].Mastery,
            $"The mastery went from {standingsBefore[topic].Mastery} to {standingsAfter[topic].Mastery}.");
        var after = await PlanWithIdsAsync(planning, Cancel);
        Assert.True(after.Blocks.Single(entry => entry.Id == block.Id).Done);
        var pasts = new Dictionary<Guid, PlanningDomain.TopicPast> { [topic] = new(after.StudyDay, after.StudyDay.AddDays(-1)) };
        Assert.Equal(before.Blocks.Where(entry => entry.Id != block.Id), after.Blocks.Where(entry => !entry.Done));
        var replan = await steps.ReplanAsync(planning, user, goal, after, topic, standingsBefore, standingsAfter, Cancel, pasts);
        Assert.True(replan.Follows(await WeekAsync(planning, Cancel)), "The days after tomorrow don't follow the new mastery.");
        Assert.True(replan.LearnWithNew <= replan.LearnWithOld, "The topic got more time after a review that raised its mastery.");
    }

    private static DateOnly Today() => PlanningDomain.TodayPlanner.TodayOf(DateTime.UtcNow);

    private static Guid IdOf(JsonElement element) => element.GetProperty("id").GetGuid();

    // The topic of every card
    private List<Guid> CardsOf(string user) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == user).Select(card => card.TopicId).ToList());

    // null while Flashcards takes too long, so it's asked again
    private static async Task DueCardsAsync(HttpClient planning, int expected)
    {
        int? last = null;
        await FlowServices.WaitForAsync(
            async () => (last = (await PlanWithIdsAsync(planning, Cancel)).DueCards) == expected,
            () => $"The plan has {last?.ToString() ?? "no"} due cards instead of {expected}.",
            FlowSteps.Timeout);
    }

    private static Task<JsonElement> StartAsync(HttpClient planning, Guid blockId) =>
        SendAsync(planning, "/sessions", new { blockId }, HttpStatusCode.Created, Cancel);

    // Asked again while a source is missing, as the app does
    private static async Task<JsonElement> ReviewAsync(HttpClient planning, JsonElement session)
    {
        var review = session.GetProperty("review");
        await WaitForAsync(
            async () =>
            {
                if (review.GetProperty("missing").GetArrayLength() == 0)
                {
                    return true;
                }

                review = (await SendAsync(planning, $"/sessions/{IdOf(session)}/review", new { }, HttpStatusCode.OK, Cancel)).GetProperty("review");
                return false;
            },
            "The review kept missing a source.");
        return review;
    }

    private static async Task FinishAsync(HttpClient planning, JsonElement session)
    {
        await SendAsync(planning, $"/sessions/{IdOf(session)}/advance", new { step = session.GetProperty("steps").GetArrayLength() - 1 }, HttpStatusCode.OK, Cancel);
        await SendAsync(planning, $"/sessions/{IdOf(session)}/complete", new { }, HttpStatusCode.OK, Cancel);
    }

    // Complete once LearningEngine has every answer, with the cards once Flashcards said how many
    private static async Task<JsonElement> ResultAsync(HttpClient planning, JsonElement session)
    {
        JsonElement result = default;
        await WaitForAsync(
            async () =>
            {
                using var response = await planning.GetAsync($"/sessions/{IdOf(session)}/result", Cancel);
                if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    return false;
                }

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                result = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
                return result.GetProperty("complete").GetBoolean() && result.GetProperty("cards").ValueKind == JsonValueKind.Number;
            },
            "The session's result never got complete.");
        return result;
    }

    private static async Task<List<JsonElement>> CardsTodayAsync(HttpClient flashcards, string query)
    {
        using var response = await flashcards.GetAsync($"/cards/today{query}", Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("cards").EnumerateArray()];
    }

    // Gives the study day the card is due next
    private static async Task<DateOnly> RateAsync(HttpClient flashcards, JsonElement card, string rating, Guid? sessionId = null)
    {
        var review = new { number = card.GetProperty("nextReviewNumber").GetInt32(), rating, responseTimeMs = 5000, sessionId };
        var reviewed = await SendAsync(flashcards, $"/cards/{IdOf(card)}/reviews", review, HttpStatusCode.OK, Cancel);
        return DateOnly.Parse(reviewed.GetProperty("dueOn").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(Guid Answer, Guid Question)> AnswerWrongAsync(HttpClient assessment, Guid topicId)
    {
        var attempt = await SendAsync(assessment, "/attempts", new { topicId }, HttpStatusCode.Created, Cancel);
        var graded = await SendAsync(
            assessment, $"/attempts/{IdOf(attempt)}/answer", new { showSolution = true, responseTimeMs = 5000 }, HttpStatusCode.OK, Cancel);
        Assert.False(graded.GetProperty("correct").GetBoolean());
        return (IdOf(attempt), attempt.GetProperty("questionId").GetGuid());
    }

    private async Task<int> AnswerAllAsync(HttpClient assessment, JsonElement quiz)
    {
        var attempts = quiz.GetProperty("questions").EnumerateArray().Select(IdOf).ToList();
        Assert.NotEmpty(attempts);
        foreach (var attempt in attempts)
        {
            await steps.AnswerAttemptRightAsync(assessment, attempt, Cancel);
        }

        return attempts.Count;
    }

    // LearningEngine has a record of every answer and every rated card
    private Task EverythingCountedAsync(string user)
    {
        var learned = services.QueryAssessment(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.OwnerId == user && attempt.AnsweredAt != null))
            + services.QueryFlashcards(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.OwnerId == user));
        return WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == user)) == learned),
            "LearningEngine never got every answer and card.");
    }
}