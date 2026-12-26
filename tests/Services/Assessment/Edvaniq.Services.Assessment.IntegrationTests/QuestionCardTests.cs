using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #450: what Flashcards gets for a card from a question answered wrong.
public sealed class QuestionCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task WrongAnswer_GivesQuestionAnswersExplanationAndSource_AndMarksTheQuestion()
    {
        var alice = NewUser();
        var question = await service.AddQuestionAsync(alice);
        var attempt = await AddAttemptAsync(question, 0);

        var (status, body) = await SaveAsync(alice, attempt);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            JsonSerializer.Serialize(new
            {
                questionId = question.Id,
                topicId = question.TopicId,
                text = question.Text,
                answers = new[] { "4" },
                explanation = question.Explanation,
                source = new { documentId = question.DocumentId, sectionId = question.SectionId, model = "simulated", promptVersion = "questions-1" },
                aiGenerated = true,
            }),
            JsonSerializer.Serialize(body));
        Assert.NotNull(SavedAt(question));
    }

    [Fact]
    public async Task EveryRightOption_IsAnAnswer()
    {
        var alice = NewUser();
        var question = Question.Create(
            Guid.NewGuid(), alice, Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist gerade?", ["2", "3", "4"], 0, "Durch zwei teilbar.", 1,
            "simulated", "questions-1", Seed.Now, QuestionType.MultipleChoice, [2, 0]);
        await AddAsync(question);
        var attempt = await AddAttemptAsync(question, null);

        var (_, body) = await SaveAsync(alice, attempt);

        Assert.Equal(["2", "4"], body.GetProperty("answers").EnumerateArray().Select(answer => answer.GetString()));
    }

    // Flashcards may ask twice, the list of mistakes keeps the first time.
    [Fact]
    public async Task SecondCall_GivesTheSame_AndKeepsTheTime()
    {
        var alice = NewUser();
        var question = await service.AddQuestionAsync(alice);
        var attempt = await AddAttemptAsync(question, 0);
        var first = await SaveAsync(alice, attempt);
        var savedAt = SavedAt(question);

        var second = await SaveAsync(alice, attempt);

        Assert.Equal((first.Status, first.Body.GetRawText()), (second.Status, second.Body.GetRawText()));
        Assert.Equal(savedAt, SavedAt(question));
    }

    [Fact]
    public async Task OpenRightAndFlaggedQuestions_GiveNoCard()
    {
        var alice = NewUser();
        var question = await service.AddQuestionAsync(alice);
        var open = await service.AddAttemptAsync(question);
        var right = await AddAttemptAsync(question, 1);
        var flagged = await service.AddQuestionAsync(alice);
        var ofFlagged = await AddAttemptAsync(flagged, 0);
        await ChangeAsync(db => db.Questions.IgnoreQueryFilters().Single(item => item.Id == flagged.Id).Flag(Seed.Now));

        foreach (var (attempt, code) in new[] { (open.Id, "notWrong"), (right, "notWrong"), (ofFlagged, "flagged") })
        {
            var (status, body) = await SaveAsync(alice, attempt);

            Assert.Equal((HttpStatusCode.Conflict, code), (status, body.GetProperty("code").GetString()));
        }

        Assert.Null(SavedAt(question));
        Assert.Null(SavedAt(flagged));
    }

    [Fact]
    public async Task ForeignAndUnknownAttempts_LookTheSame_AndMarkNothing()
    {
        var question = await service.AddQuestionAsync(NewUser());
        var attempt = await AddAttemptAsync(question, 0);

        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(NewUser(), attempt)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(question.OwnerId, Guid.NewGuid())).Status);

        Assert.Null(SavedAt(question));
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    // Null shows the solution.
    private async Task<Guid> AddAttemptAsync(Question question, int? option)
    {
        var attempt = Attempt.Ask(question, question.TopicId!.Value, Seed.Now);
        if (option is { } chosen)
        {
            attempt.Answer(question, chosen, 0, Seed.Now);
        }
        else
        {
            attempt.Reveal(question, 0, Seed.Now);
        }

        await AddAsync(attempt);
        return attempt.Id;
    }

    private Task AddAsync(object entity) => ChangeAsync(db => db.Add(entity));

    private async Task ChangeAsync(Action<AssessmentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private DateTime? SavedAt(Question question)
    {
        using var scope = service.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().Questions.IgnoreQueryFilters().Single(item => item.Id == question.Id).SavedAsCardAt;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(string user, Guid attempt)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.PostAsync($"/attempts/{attempt}/card", null, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }
}