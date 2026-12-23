using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Assessment.Api;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #477: the team lists flagged questions of every user without seeing whose they are.
public sealed class ReportCommandTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_ShowsFlaggedQuestionsOfEveryUser_WithContentKindAndTime()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var ofAlice = await AddAsync(alice);
        var ofBob = await AddAsync(bob);
        var unflagged = await AddAsync(alice);
        await FlagAsync(alice, ofAlice.Id, "inappropriate");
        await FlagAsync(bob, ofBob.Id);

        var (exitCode, output, error) = await RunAsync("reports", "list");

        Assert.Equal(ReportCommand.Ok, exitCode);
        Assert.Empty(error);
        var flaggedAt = Stored(ofAlice.Id).FlaggedAt!.Value;
        Assert.Contains(
            string.Join(
                Environment.NewLine,
                $"question {ofAlice.Id:D} flagged {flaggedAt:yyyy-MM-dd HH:mm:ss} UTC, reason: inappropriate",
                $"  {ofAlice.Text}",
                "  [ ] drei",
                "  [x] vier",
                "  explanation: Zwei und zwei ist vier.",
                "  made by: simulated, questions-1"),
            output,
            StringComparison.Ordinal);
        Assert.Contains($"question {ofBob.Id:D} flagged {Stored(ofBob.Id).FlaggedAt:yyyy-MM-dd HH:mm:ss} UTC, reason: not given", output, StringComparison.Ordinal);
        Assert.True(output.IndexOf($"{ofAlice.Id:D}", StringComparison.Ordinal) < output.IndexOf($"{ofBob.Id:D}", StringComparison.Ordinal));
        Assert.DoesNotContain($"{unflagged.Id:D}", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_NamesNeitherTheUser_NorTheirTopicOrMaterial()
    {
        var alice = NewUser("alice");
        var question = await AddAsync(alice);
        await FlagAsync(alice, question.Id);

        var (_, output, _) = await RunAsync("reports", "list");

        Assert.Contains($"{question.Id:D}", output, StringComparison.Ordinal);
        Assert.DoesNotContain(alice, output, StringComparison.OrdinalIgnoreCase);
        Assert.All(
            new[] { question.TopicId!.Value, question.DocumentId, question.SectionId },
            id => Assert.DoesNotContain($"{id:D}", output, StringComparison.OrdinalIgnoreCase));
    }

    // Escape sequences in generated text could rewrite what the terminal shows.
    [Fact]
    public async Task List_DropsControlCharacters()
    {
        var alice = NewUser("alice");
        var marker = Guid.NewGuid().ToString("N");
        var question = await AddAsync(alice, $"{marker}\u001b[2J\nWas?");
        await FlagAsync(alice, question.Id);

        var (_, output, _) = await RunAsync("reports", "list");

        Assert.Contains($"  {marker} [2J Was?", output, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', output);
    }

    [Fact]
    public async Task Done_TakesTheReportOffTheList_AndLeavesTheQuestionPaused()
    {
        var alice = NewUser("alice");
        var (handled, open) = (await AddAsync(alice), await AddAsync(alice));
        await FlagAsync(alice, handled.Id);
        await FlagAsync(alice, open.Id);

        var (exitCode, output, error) = await RunAsync("reports", "done", $"{handled.Id}");

        Assert.Equal((ReportCommand.Ok, $"done {handled.Id:D}", ""), (exitCode, output.Trim(), error));
        var (_, list, _) = await RunAsync("reports", "list");
        Assert.DoesNotContain($"{handled.Id:D}", list, StringComparison.Ordinal);
        Assert.Contains($"{open.Id:D}", list, StringComparison.Ordinal);
        Assert.NotNull(Stored(handled.Id).FlaggedAt);

        // A repeated flag opens nothing again.
        await FlagAsync(alice, handled.Id);
        Assert.DoesNotContain($"{handled.Id:D}", (await RunAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Done_WithoutAnOpenReport_IsRefused_AndChangesNothing()
    {
        var alice = NewUser("alice");
        var (unflagged, handled) = (await AddAsync(alice), await AddAsync(alice));
        await FlagAsync(alice, handled.Id);
        await RunAsync("reports", "done", $"{handled.Id}");
        var handledAt = Stored(handled.Id).ReportHandledAt;
        Assert.NotNull(handledAt);

        foreach (var id in new[] { Guid.NewGuid(), unflagged.Id, handled.Id })
        {
            var (exitCode, output, error) = await RunAsync("reports", "done", $"{id}");

            Assert.Equal((ReportCommand.Refused, "", $"no open report {id:D}"), (exitCode, output, error.Trim()));
        }

        Assert.Null(Stored(unflagged.Id).ReportHandledAt);
        Assert.Equal(handledAt, Stored(handled.Id).ReportHandledAt);
    }

    [Theory]
    [InlineData("reports")]
    [InlineData("reports", "done")]
    [InlineData("reports", "done", "not-a-guid")]
    [InlineData("reports", "list", "all")]
    public async Task OtherArguments_PrintTheUsage(params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(args);

        Assert.Equal((ReportCommand.Invalid, ""), (exitCode, output));
        Assert.Contains("reports list", error, StringComparison.Ordinal);
    }

    // One line per new report and one with the count, both without content.
    [Fact]
    public async Task LogLines_CountReports_AndNameNothing()
    {
        var alice = NewUser("alice");
        var question = await AddAsync(alice);
        var before = Lines("ReportReceived").Count;

        await FlagAsync(alice, question.Id);
        await FlagAsync(alice, question.Id);
        service.Services.GetRequiredService<ReportReminder>().RunOnce();

        var received = Lines("ReportReceived");
        Assert.Equal(before + 1, received.Count);
        Assert.Equal("A question was reported", received[^1].Message);
        var open = Lines("ReportsOpen")[^1];
        Assert.Equal($"Reports of questions still open: {OpenReports()}", open.Message);
        string[] secrets = [question.Text, .. question.Options, question.Explanation];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, open.Text, StringComparison.OrdinalIgnoreCase));
        Assert.All(received, line => Assert.All(secrets, secret => Assert.DoesNotContain(secret, line.Text, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(alice, received[^1].Message + open.Message, StringComparison.OrdinalIgnoreCase);
    }

    // The running API can't read across users.
    [Fact]
    public void Api_HasNoReports()
    {
        using var scope = service.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<IReports>());
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task<Question> AddAsync(string owner, string? text = null)
    {
        var question = Question.Create(
            Guid.NewGuid(), owner, Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), text ?? $"Was ist 2 + 2? {Guid.NewGuid():N}", ["drei", "vier"], 1,
            "Zwei und zwei ist vier.", 1, "simulated", "questions-1", Seed.Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.Add(question);
        await db.SaveChangesAsync(Cancel);
        return question;
    }

    private async Task FlagAsync(string user, Guid questionId, string? reason = null)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.PostAsJsonAsync($"/questions/{questionId}/flag", new { reason }, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // The service as the command builds it: same database, plus what ReportCommand.Register adds.
    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(ReportCommand.Register));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await ReportCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private List<TestLogEntry> Lines(string eventName) => [.. service.Logs.Entries.Where(entry => entry.EventName == eventName)];

    private int OpenReports() =>
        Query(db => db.Questions.IgnoreQueryFilters().Count(question => question.FlaggedAt != null && question.ReportHandledAt == null));

    private Question Stored(Guid id) => Query(db => db.Questions.IgnoreQueryFilters().AsNoTracking().Single(question => question.Id == id));

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}