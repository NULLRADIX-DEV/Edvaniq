using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #474: a flagged summary is hidden at once, a new one only comes once the team is done
public sealed class SummaryFlagTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Title = "Geheimer Titel";

    private const string Material = """
        # Photosynthese
        Licht spaltet in den Blättern Wasser, dabei entsteht Sauerstoff für die Luft. Aus Kohlendioxid und Wasser baut die Pflanze Zucker.
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FlaggedSummary_ComesWithoutText_AndTheOtherLengthsStay()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        var text = (await ReadyAsync(alice, topic, "short")).GetProperty("text").GetString()!;
        await ReadyAsync(alice, topic, "standard");

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, topic));

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            var (status, body) = await SendAsync(alice, method, topic, "short");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.DoesNotContain(text, body.GetRawText(), StringComparison.Ordinal);
            Assert.Equal("flagged", body.GetProperty("status").GetString());
            Assert.All(
                new[] { "text", "model", "promptVersion", "failureReason" },
                name => Assert.Equal(JsonValueKind.Null, body.GetProperty(name).ValueKind));
            Assert.Empty(body.GetProperty("sources").EnumerateArray());
        }

        var (_, other) = await SendAsync(alice, HttpMethod.Get, topic, "standard");
        Assert.Equal("ready", other.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(other.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task AskingAgain_WritesNothing_AndAsksNoAi()
    {
        var alice = NewUser();
        var (topic, document) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic);
        var before = Stored(topic);

        await SendAsync(alice, HttpMethod.Post, topic, "short");
        await WriteAsync();

        var after = Stored(topic);
        Assert.Equal((before.Id, SummaryStatus.Ready, before.FlaggedAt), (after.Id, after.Status, after.FlaggedAt));
        Assert.Equal(1, SummaryCalls(document));
    }

    [Theory]
    [InlineData("wrong", ReportReason.Wrong)]
    [InlineData("inappropriate", ReportReason.Inappropriate)]
    [InlineData(null, null)]
    public async Task SecondFlag_ChangesNothing(string? reason, ReportReason? expected)
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        var lines = Lines("ReportReceived").Count;
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, topic, new { reason }));
        var first = Stored(topic);

        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, topic, new { reason = "wrong" }));

        var second = Stored(topic);
        Assert.NotNull(first.FlaggedAt);
        Assert.Equal((first.FlaggedAt, expected), (second.FlaggedAt, second.ReportReason));
        Assert.Equal(lines + 1, Lines("ReportReceived").Count);
    }

    [Fact]
    public async Task OtherUser_CannotFlagASummary()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");

        using var bob = ClientFor(NewUser());
        await IsolationCheck.LooksUnknownAsync(bob, "POST", id => $"/topics/{id}/summaries/short/flag", topic);

        Assert.Null(Stored(topic).FlaggedAt);
        var (_, body) = await SendAsync(alice, HttpMethod.Get, topic, "short");
        Assert.Equal("ready", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task WithoutAReadySummary_IsNotFound()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await SendAsync(alice, HttpMethod.Post, topic, "short");

        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(alice, topic));
        await WriteAsync();
        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(alice, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, await FlagAsync(alice, topic, length: "detailed"));

        Assert.Null(Stored(topic).FlaggedAt);
    }

    [Theory]
    [InlineData("short", "spam")]
    [InlineData("short", "0")]
    [InlineData("long", "wrong")]
    public async Task UnknownReasonOrLength_IsInvalid_AndFlagsNothing(string length, string reason)
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");

        Assert.Equal(HttpStatusCode.BadRequest, await FlagAsync(alice, topic, new { reason }, length));

        Assert.Null(Stored(topic).FlaggedAt);
    }

    [Fact]
    public async Task List_ShowsTheSummary_ButNeitherUserNorTopicNorMaterial()
    {
        var alice = NewUser();
        var (topic, document) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic, new { reason = "wrong" });
        var summary = Stored(topic);

        var (exitCode, output, error) = await RunAsync("reports", "list");

        Assert.Equal((ReportCommand.Ok, ""), (exitCode, error));
        var expected = new[]
        {
            $"summary {summary.Id:D} flagged {summary.FlaggedAt:yyyy-MM-dd HH:mm:ss} UTC, reason: wrong",
            "  length: short",
        }
            .Concat(summary.Text!.Split('\n').Select(line => $"  {line}"))
            .Append($"  made by: {summary.Model}, {summary.PromptVersion}");
        Assert.Contains(string.Join(Environment.NewLine, expected), output, StringComparison.Ordinal);
        Assert.All(
            new[] { alice, $"{topic:D}", $"{document:D}", Title },
            hidden => Assert.DoesNotContain(hidden, output, StringComparison.OrdinalIgnoreCase));
    }

    // Without dropping the kept answer, the same text would come back
    [Fact]
    public async Task Delete_TakesTheSummary_AndTheNextRequestAsksTheAiAgain()
    {
        var alice = NewUser();
        var (topic, document) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic);
        var flagged = Stored(topic).Id;

        var (exitCode, output, error) = await RunAsync("reports", "delete", $"{flagged}");

        Assert.Equal((ReportCommand.Ok, $"deleted {flagged:D}", ""), (exitCode, output.Trim(), error));
        Assert.Equal((alice, ReportVerdict.Deleted), Assert.Single(Decisions(flagged).Select(decision => (decision.OwnerId, decision.Verdict))));
        Assert.DoesNotContain($"{flagged:D}", (await RunAsync("reports", "list")).Output, StringComparison.Ordinal);
        var (gone, _) = await SendAsync(alice, HttpMethod.Get, topic, "short");
        Assert.Equal(HttpStatusCode.NotFound, gone);

        var written = await ReadyAsync(alice, topic, "short");
        Assert.False(string.IsNullOrWhiteSpace(written.GetProperty("text").GetString()));
        Assert.NotEqual(flagged, Stored(topic).Id);
        Assert.Equal(2, SummaryCalls(document));
    }

    [Fact]
    public async Task Release_BringsTheSameTextBack_AndTheUserMayFlagItAgain()
    {
        var alice = NewUser();
        var (topic, document) = await TopicAsync(alice);
        var text = (await ReadyAsync(alice, topic, "short")).GetProperty("text").GetString();
        await FlagAsync(alice, topic, new { reason = "wrong" });
        var flagged = Stored(topic);

        var (exitCode, output, error) = await RunAsync("reports", "release", $"{flagged.Id}");

        Assert.Equal((ReportCommand.Ok, $"released {flagged.Id:D}", ""), (exitCode, output.Trim(), error));
        var (_, body) = await SendAsync(alice, HttpMethod.Get, topic, "short");
        Assert.Equal(("ready", text), (body.GetProperty("status").GetString(), body.GetProperty("text").GetString()));
        Assert.NotEmpty(body.GetProperty("sources").EnumerateArray());
        Assert.Equal(1, SummaryCalls(document));
        var decision = Assert.Single(Decisions(flagged.Id));
        Assert.Equal(
            (alice, ReportVerdict.Released, ReportReason.Wrong, flagged.FlaggedAt!.Value),
            (decision.OwnerId, decision.Verdict, decision.Reason, decision.FlaggedAt));

        await FlagAsync(alice, topic, new { reason = "inappropriate" });
        Assert.Equal(ReportReason.Inappropriate, Stored(topic).ReportReason);
        Assert.Contains($"{flagged.Id:D}", (await RunAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decisions_AreForgottenAfterThirtyDays_OpenReportsStay()
    {
        var alice = NewUser();
        var (old, recent, open) = ((await TopicAsync(alice)).Topic, (await TopicAsync(alice)).Topic, (await TopicAsync(alice)).Topic);
        foreach (var topic in new[] { old, recent, open })
        {
            await ReadyAsync(alice, topic, "short");
            await FlagAsync(alice, topic);
        }

        var limit = DateTime.UtcNow.AddDays(-ReportDecision.RetentionDays);
        foreach (var (topic, decidedAt) in new[] { (old, limit.AddHours(-1)), (recent, limit.AddHours(1)) })
        {
            var id = Stored(topic).Id;
            await RunAsync("reports", "release", $"{id}");
            using var scope = service.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ContentDbContext>().ReportDecisions.IgnoreQueryFilters()
                .Where(decision => decision.ItemId == id)
                .ExecuteUpdateAsync(update => update.SetProperty(decision => decision.DecidedAt, decidedAt), Cancel);
        }

        service.Services.GetRequiredService<ReportDecisionRetention>().RunOnce();

        Assert.Empty(Decisions(Stored(old).Id));
        Assert.Single(Decisions(Stored(recent).Id));
        Assert.NotNull(Stored(open).FlaggedAt);
        Assert.Equal(HttpStatusCode.NoContent, await FlagAsync(alice, old));
    }

    [Fact]
    public async Task DeletedUser_LeavesNoReportForTheTeam()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic);
        var id = Stored(topic).Id;
        Assert.Contains($"{id:D}", (await RunAsync("reports", "list")).Output, StringComparison.Ordinal);

        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(UserDeleted)).Subject, Guid.NewGuid(), JsonSerializer.Serialize(new UserDeleted(alice), JsonSerializerOptions.Web), null),
            Cancel);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Query(db => db.TopicSummaries.IgnoreQueryFilters().Any(summary => summary.Id == id)))
        {
            Assert.True(DateTime.UtcNow < deadline, "The deletion was not handled.");
            await Task.Delay(100, Cancel);
        }

        Assert.DoesNotContain($"{id:D}", (await RunAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecisionsAtOnce_OnlyOneCounts()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic);
        var id = Stored(topic).Id;

        var results = await Task.WhenAll(new[] { "release", "delete", "release", "delete" }.Select(command => RunAsync("reports", command, $"{id}")));

        Assert.Single(results, result => result.ExitCode == ReportCommand.Ok);
        Assert.Equal(3, results.Count(result => result.ExitCode == ReportCommand.Refused));
        var released = Assert.Single(Decisions(id)).Verdict == ReportVerdict.Released;
        Assert.Equal(released, Query(db => db.TopicSummaries.IgnoreQueryFilters().Any(summary => summary.Id == id)));
    }

    [Theory]
    [InlineData("release")]
    [InlineData("delete")]
    public async Task WithoutAnOpenReport_TheDecisionIsRefused_AndChangesNothing(string command)
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        var unflagged = Stored(topic).Id;

        foreach (var id in new[] { Guid.NewGuid(), unflagged })
        {
            var (exitCode, output, error) = await RunAsync("reports", command, $"{id}");

            Assert.Equal((ReportCommand.Refused, "", $"no open report {id:D}"), (exitCode, output, error.Trim()));
        }

        Assert.Equal(unflagged, Stored(topic).Id);
        Assert.Empty(Decisions(unflagged));
        Assert.True(Query(db => db.AiAnswers.IgnoreQueryFilters().Any(answer => answer.OwnerId == alice)));
    }

    [Theory]
    [InlineData("reports")]
    [InlineData("reports", "release")]
    [InlineData("reports", "delete", "not-a-guid")]
    [InlineData("reports", "done", "0a1b2c3d-4e5f-4a6b-9c7d-8e9f0a1b2c3d")]
    [InlineData("reports", "list", "all")]
    public async Task OtherArguments_PrintTheUsage(params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(args);

        Assert.Equal((ReportCommand.Invalid, ""), (exitCode, output));
        Assert.Contains("reports list", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogLines_CountReports_AndNameNothing()
    {
        var alice = NewUser();
        var (topic, _) = await TopicAsync(alice);
        await ReadyAsync(alice, topic, "short");
        await FlagAsync(alice, topic);
        var summary = Stored(topic);

        service.Services.GetRequiredService<ReportReminder>().RunOnce();

        var received = Lines("ReportReceived")[^1];
        var open = Lines("ReportsOpen")[^1];
        var count = Query(db => db.TopicSummaries.IgnoreQueryFilters().Count(item => item.FlaggedAt != null));
        Assert.Equal("A summary was reported", received.Message);
        Assert.Equal($"Reports of summaries still open: {count}", open.Message);
        Assert.All(
            from line in new[] { received, open }
            from hidden in new[] { alice, summary.Text!, $"{summary.Id:D}", $"{topic:D}" }
            select (line, hidden),
            entry => Assert.DoesNotContain(entry.hidden, entry.line.Message, StringComparison.OrdinalIgnoreCase));
    }

    // The running API can't read across users
    [Fact]
    public void Api_HasNoReports()
    {
        using var scope = service.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<IReports>());
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private async Task<(Guid Topic, Guid Document)> TopicAsync(string owner)
    {
        var document = Document.Paste(owner, service.Planning.GoalOf(owner), Title, Material, DateTime.UtcNow, usesTestDouble: true);
        var sections = document.Split();
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        db.Documents.Add(document);
        db.Sections.AddRange(sections);
        await db.SaveChangesAsync(Cancel);
        var topic = Guid.NewGuid();
        service.Material.Give(owner, topic, [.. sections.Select(section => (document.Id, section.Id))]);
        return (topic, document.Id);
    }

    private async Task<JsonElement> ReadyAsync(string user, Guid topic, string length)
    {
        await SendAsync(user, HttpMethod.Post, topic, length);
        await WriteAsync();
        var (_, body) = await SendAsync(user, HttpMethod.Get, topic, length);
        Assert.Equal("ready", body.GetProperty("status").GetString());
        return body;
    }

    private async Task WriteAsync() =>
        await ActivatorUtilities
            .CreateInstance<SummaryWriter>(service.Services, service.Services.GetRequiredService<TestDoubleAi>().Client)
            .WriteWaitingAsync(Cancel);

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(string user, HttpMethod method, Guid topic, string length)
    {
        using var client = ClientFor(user);
        using var request = new HttpRequestMessage(method, $"/topics/{topic}/summaries/{length}");
        using var response = await client.SendAsync(request, Cancel);
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<JsonElement>(Cancel) : default);
    }

    private async Task<HttpStatusCode> FlagAsync(string user, Guid topic, object? body = null, string length = "short")
    {
        using var client = ClientFor(user);
        using var content = body is null ? null : JsonContent.Create(body);
        using var response = await client.PostAsync($"/topics/{topic}/summaries/{length}/flag", content, Cancel);
        return response.StatusCode;
    }

    // The service as the command builds it: same database, plus what ReportCommand.Register adds
    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(ReportCommand.Register));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await ReportCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private List<TestLogEntry> Lines(string eventName) => [.. service.Logs.Entries.Where(entry => entry.EventName == eventName)];

    private TopicSummary Stored(Guid topic) =>
        Query(db => db.TopicSummaries.IgnoreQueryFilters().AsNoTracking().Single(summary => summary.TopicId == topic && summary.Length == SummaryLength.Short));

    private List<ReportDecision> Decisions(Guid summary) =>
        Query(db => db.ReportDecisions.IgnoreQueryFilters().AsNoTracking().Where(decision => decision.ItemId == summary).ToList());

    private int SummaryCalls(Guid document) =>
        Query(db => db.AiAttempts.IgnoreQueryFilters()
            .Where(attempt => attempt.DocumentId == document && attempt.Purpose == AiAttempt.Summary)
            .Select(attempt => attempt.CallId).Distinct().Count());

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }
}