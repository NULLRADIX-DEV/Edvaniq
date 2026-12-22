using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #456: the caller's deliverable questions with a wrong last answer, the newest first.
public sealed class MistakeTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task WrongAndShownSolutions_NewestFirst_UpToTheLimit()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (topic, questions) = await AddTopicAsync(alice, goal, count: 4);
        var wrong = await AnswerAsync(questions[0], right: false, minutes: 1);
        var later = await AnswerAsync(questions[1], right: false, minutes: 2);
        var shown = await RevealAsync(questions[2], minutes: 3);
        await AnswerAsync(questions[3], right: true, minutes: 4);

        var (status, all) = await MistakesAsync(alice, $"learningGoalId={goal}");
        var (_, two) = await MistakesAsync(alice, $"learningGoalId={goal}&limit=2");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([shown, later, wrong], all.Select(mistake => mistake.AnswerId));
        Assert.Equal([questions[2].Id, questions[1].Id, questions[0].Id], all.Select(mistake => mistake.QuestionId));
        Assert.All(all, mistake => Assert.Equal((topic, false), (mistake.TopicId, mistake.SavedAsCard)));
        Assert.Equal([shown, later], two.Select(mistake => mistake.AnswerId));
    }

    // Only the last answer counts: right after wrong is no mistake, wrong after right is.
    [Fact]
    public async Task LastAnswer_DecidesPerQuestion()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (_, questions) = await AddTopicAsync(alice, goal, count: 2);
        await AnswerAsync(questions[0], right: false, minutes: 1);
        await AnswerAsync(questions[0], right: true, minutes: 2);
        await AnswerAsync(questions[1], right: true, minutes: 1);
        var last = await AnswerAsync(questions[1], right: false, minutes: 2);
        await AnswerAsync(questions[1], right: false, minutes: 0);

        var (_, mistakes) = await MistakesAsync(alice, $"learningGoalId={goal}");

        Assert.Equal([last], mistakes.Select(mistake => mistake.AnswerId));
    }

    // Someone else's goal, another goal and a hidden topic give nothing, like a goal without mistakes.
    [Fact]
    public async Task OtherUsersGoals_AndHiddenTopics_StayOut()
    {
        var (alice, bob) = (User.New("alice"), User.New("bob"));
        var (goal, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (_, shownTopic) = await AddTopicAsync(alice, goal, count: 1);
        var (_, hiddenTopic) = await AddTopicAsync(alice, goal, count: 1, hidden: true);
        var (_, otherTopic) = await AddTopicAsync(alice, other, count: 1);
        var kept = await AnswerAsync(shownTopic[0], right: false, minutes: 1);
        await AnswerAsync(hiddenTopic[0], right: false, minutes: 2);
        await AnswerAsync(otherTopic[0], right: false, minutes: 3);

        var (_, own) = await MistakesAsync(alice, $"learningGoalId={goal}");
        var (bobStatus, ofBob) = await MistakesAsync(bob, $"learningGoalId={goal}");

        Assert.Equal([kept], own.Select(mistake => mistake.AnswerId));
        Assert.Equal(HttpStatusCode.OK, bobStatus);
        Assert.Empty(ofBob);
    }

    // A question made into a card is marked, at the time of the first card only.
    [Fact]
    public async Task SavedAsCard_IsMarked_OnceAndForAll()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (_, questions) = await AddTopicAsync(alice, goal, count: 2);
        await AnswerAsync(questions[0], right: false, minutes: 1);
        await AnswerAsync(questions[1], right: false, minutes: 2);
        var first = service.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        await MarkSavedAsCardAsync(questions[0].Id, first);
        await MarkSavedAsCardAsync(questions[0].Id, first.AddHours(1));

        var (_, mistakes) = await MistakesAsync(alice, $"learningGoalId={goal}");

        Assert.Equal([false, true], mistakes.Select(mistake => mistake.SavedAsCard));
        Assert.Equal(first, Query(db => db.Questions.IgnoreQueryFilters().Single(question => question.Id == questions[0].Id).SavedAsCardAt!.Value), TimeSpan.FromMilliseconds(1));
    }

    // A deleted document takes its questions and their mistakes along.
    [Fact]
    public async Task QuestionsOfADeletedDocument_AreNoMistakes()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (_, questions) = await AddTopicAsync(alice, goal, count: 2);
        await AnswerAsync(questions[0], right: false, minutes: 1);
        var kept = await AnswerAsync(questions[1], right: false, minutes: 2);

        using (var scope = service.Services.CreateScope())
        {
            var documents = scope.ServiceProvider.GetRequiredService<IDeletedDocuments>();
            await documents.RemoveAsync(alice.Id, questions[0].DocumentId, Seed.Now, TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var (_, mistakes) = await MistakesAsync(alice, $"learningGoalId={goal}");

        Assert.Equal([kept], mistakes.Select(mistake => mistake.AnswerId));
    }

    // Only the named fields: nothing of the question, its options or the chosen one.
    [Fact]
    public async Task Mistake_NamesOnlyItsFields()
    {
        var alice = User.New("alice");
        var goal = Guid.NewGuid();
        var (_, questions) = await AddTopicAsync(alice, goal, count: 1);
        await AnswerAsync(questions[0], right: false, minutes: 1);

        using var client = ClientFor(alice);
        var body = await client.GetFromJsonAsync<JsonElement>($"/answers/mistakes?learningGoalId={goal}", TestContext.Current.CancellationToken);

        Assert.Equal(["questions"], body.EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            new[] { "answerId", "answeredAt", "questionId", "savedAsCard", "topicId" }.Order(StringComparer.Ordinal),
            body.GetProperty("questions")[0].EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("learningGoalId=kaputt")]
    [InlineData("learningGoalId=00000000-0000-0000-0000-000000000001&limit=0")]
    [InlineData("learningGoalId=00000000-0000-0000-0000-000000000001&limit=21")]
    public async Task MissingGoal_OrLimitOutOfRange_IsABadRequest(string query)
    {
        var (status, _) = await MistakesAsync(User.New("alice"), query);

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task LimitOfTwenty_IsAllowed()
    {
        var (status, _) = await MistakesAsync(User.New("alice"), $"learningGoalId={Guid.NewGuid()}&limit=20");

        Assert.Equal(HttpStatusCode.OK, status);
    }

    private sealed record User(string Id, string Token)
    {
        public static User New(string name)
        {
            var id = $"{name}-{Guid.NewGuid():N}";
            return new(id, TestTokens.Create(id));
        }
    }

    private sealed record MistakeDto(Guid QuestionId, Guid TopicId, Guid AnswerId, DateTime AnsweredAt, bool SavedAsCard);

    private sealed record MistakeListDto(List<MistakeDto> Questions);

    // A known topic of the goal with single choice questions of own documents, option 1 is right.
    private async Task<(Guid Topic, List<Question> Questions)> AddTopicAsync(User user, Guid goal, int count, bool hidden = false)
    {
        var topicId = Guid.NewGuid();
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(user.Id, topicId, goal, hidden));
        var questions = Enumerable.Range(0, count)
            .Select(i => Question.Create(
                Guid.NewGuid(), user.Id, topicId, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {i}", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
                "simulated", "questions-1", Seed.Now))
            .ToList();
        db.Questions.AddRange(questions);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (topicId, questions);
    }

    private Task<Guid> AnswerAsync(Question question, bool right, int minutes) =>
        StoreAsync(question, minutes, (attempt, at) => attempt.Answer(question, right ? 1 : 0, 0, at));

    private Task<Guid> RevealAsync(Question question, int minutes) =>
        StoreAsync(question, minutes, (attempt, at) => attempt.Reveal(question, 0, at));

    private async Task<Guid> StoreAsync(Question question, int minutes, Action<Attempt, DateTime> answer)
    {
        var attempt = Attempt.Ask(question, question.TopicId!.Value, Seed.Now);
        answer(attempt, Seed.Now.AddMinutes(minutes));
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Attempts.Add(attempt);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return attempt.Id;
    }

    private async Task MarkSavedAsCardAsync(Guid questionId, DateTime savedAt)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        var question = await db.Questions.IgnoreQueryFilters().SingleAsync(item => item.Id == questionId, TestContext.Current.CancellationToken);
        question.MarkSavedAsCard(savedAt);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }

    private HttpClient ClientFor(User user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        return client;
    }

    private async Task<(HttpStatusCode Status, List<MistakeDto> Mistakes)> MistakesAsync(User user, string query)
    {
        using var client = ClientFor(user);
        using var response = await client.GetAsync($"/answers/mistakes?{query}", TestContext.Current.CancellationToken);
        return response.IsSuccessStatusCode
            ? (response.StatusCode, (await response.Content.ReadFromJsonAsync<MistakeListDto>(TestContext.Current.CancellationToken))!.Questions)
            : (response.StatusCode, []);
    }
}