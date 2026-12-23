using Edvaniq.Services.Assessment.Api;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// Questions only come from events, the API has no way to add one. The tests put them into the database.
internal static class Seed
{
    public static readonly DateTime Now = new(2026, 11, 9, 9, 0, 0, DateTimeKind.Utc);

    public static Question Question(string owner, Guid? id = null) =>
        Domain.Question.Create(
            id ?? Guid.NewGuid(), owner, Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Now);

    // #456: savedAsCard marks it as a card, gone with the question when its user is deleted.
    public static async Task<Question> AddQuestionAsync(this ServiceFactory service, string owner, Guid? id = null, bool savedAsCard = false)
    {
        var question = Question(owner, id);
        if (savedAsCard)
        {
            question.MarkSavedAsCard(Now);
        }

        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.Add(question);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return question;
    }

    // A topic as TopicsChanged would have made it known.
    public static async Task AddKnownTopicAsync(this ServiceFactory service, string owner, Guid topicId)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(owner, topicId, Guid.Empty, hidden: false));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<Attempt> AddAttemptAsync(this ServiceFactory service, Question question)
    {
        var attempt = Attempt.Ask(question, Guid.NewGuid(), Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Attempts.Add(attempt);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return attempt;
    }

    // The service as the command builds it: same database, plus what ReportCommand.Register adds.
    public static async Task<(int ExitCode, string Output, string Error)> RunReportsAsync(this ServiceFactory service, params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(ReportCommand.Register));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await ReportCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }
}