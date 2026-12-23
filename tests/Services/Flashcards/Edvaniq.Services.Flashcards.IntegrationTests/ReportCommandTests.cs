using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #477: the team sees flagged cards of every user, never whose they are and only generated text.
public sealed class ReportCommandTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task List_ShowsFlaggedCardsOfEveryUser_WithoutTextOrUser()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var (front, back) = ($"Frage {Guid.NewGuid():N}", $"Antwort {Guid.NewGuid():N}");
        var ofAlice = await service.AddCardAsync(alice, front, back);
        var ofBob = await service.AddCardAsync(bob);
        var unflagged = await service.AddCardAsync(alice);
        await FlagAsync(alice, ofAlice.Id, "wrong");
        await FlagAsync(bob, ofBob.Id);

        var (exitCode, output, error) = await RunAsync("reports", "list");

        Assert.Equal((ReportCommand.Ok, ""), (exitCode, error));
        var flaggedAt = Stored(ofAlice.Id).FlaggedAt!.Value;
        Assert.Contains(
            $"card {ofAlice.Id:D} flagged {flaggedAt:yyyy-MM-dd HH:mm:ss} UTC, reason: wrong, written by the user, text not shown", output, StringComparison.Ordinal);
        Assert.Contains($"card {ofBob.Id:D} flagged {Stored(ofBob.Id).FlaggedAt:yyyy-MM-dd HH:mm:ss} UTC, reason: not given,", output, StringComparison.Ordinal);
        Assert.True(output.IndexOf($"{ofAlice.Id:D}", StringComparison.Ordinal) < output.IndexOf($"{ofBob.Id:D}", StringComparison.Ordinal));
        string[] hidden = [alice, bob, front, back, $"{ofAlice.TopicId:D}", $"{unflagged.Id:D}"];
        Assert.All(hidden, value => Assert.DoesNotContain(value, output, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task List_ShowsTheTextOfAGeneratedCard_ButNotOnceTheUserChangedIt()
    {
        var alice = NewUser("alice");
        var (front, back, changed) = ($"Frage {Guid.NewGuid():N}", $"Antwort {Guid.NewGuid():N}", $"Meine {Guid.NewGuid():N}");
        var generated = await service.AddGeneratedCardAsync(alice, $"{front}\u001b[2J", back);
        var edited = await service.AddGeneratedCardAsync(alice, back: $"{back} zwei", changedFront: changed);
        await FlagAsync(alice, generated.Id);
        await FlagAsync(alice, edited.Id);

        var output = (await RunAsync("reports", "list")).Output;

        Assert.Contains($"  front: {front} [2J", output, StringComparison.Ordinal);
        Assert.Contains($"  back: {back}{Environment.NewLine}  made by: simulated, questions-9", output, StringComparison.Ordinal);
        Assert.Matches($"card {edited.Id:D} flagged .* UTC, reason: not given, written by the user, text not shown", output);
        Assert.DoesNotContain(changed, output, StringComparison.Ordinal);
        Assert.DoesNotContain($"{back} zwei", output, StringComparison.Ordinal);
        Assert.DoesNotContain(alice, output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BothDirections_AreOneReport_AndEitherIdHandlesIt()
    {
        var alice = NewUser("alice");
        var pair = await service.AddPairAsync(alice);
        await FlagAsync(alice, pair[0].Id);
        var listed = pair.Single(card => card.Id == pair.Min(entry => entry.Id));
        var other = pair.Single(card => card.Id != listed.Id);
        var version = Stored(other.Id).Version;

        var before = (await RunAsync("reports", "list")).Output;
        var (exitCode, output, error) = await RunAsync("reports", "done", $"{other.Id}");
        var after = (await RunAsync("reports", "list")).Output;

        Assert.Contains($"{listed.Id:D}", before, StringComparison.Ordinal);
        Assert.DoesNotContain($"{other.Id:D}", before, StringComparison.Ordinal);
        Assert.Equal((ReportCommand.Ok, $"done {other.Id:D}", ""), (exitCode, output.Trim(), error));
        Assert.DoesNotContain($"{listed.Id:D}", after, StringComparison.Ordinal);
        Assert.All(pair, card => Assert.NotNull(Stored(card.Id).ReportHandledAt));
        Assert.All(pair, card => Assert.NotNull(Stored(card.Id).FlaggedAt));
        Assert.All(pair, card => Assert.Equal(version + 1, Stored(card.Id).Version));
    }

    [Fact]
    public async Task Done_LeavesOtherReportsOpen()
    {
        var alice = NewUser("alice");
        var (handled, open) = (await service.AddCardAsync(alice), await service.AddCardAsync(alice));
        await FlagAsync(alice, handled.Id);
        await FlagAsync(alice, open.Id);

        await RunAsync("reports", "done", $"{handled.Id}");

        var (_, output, _) = await RunAsync("reports", "list");
        Assert.DoesNotContain($"{handled.Id:D}", output, StringComparison.Ordinal);
        Assert.Contains($"{open.Id:D}", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Done_WithoutAnOpenReport_IsRefused_AndChangesNothing()
    {
        var alice = NewUser("alice");
        var (unflagged, handled) = (await service.AddCardAsync(alice), await service.AddCardAsync(alice));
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

    // One line per new report and one with the count, both directions count once, no content.
    [Fact]
    public async Task LogLines_CountReports_AndNameNothing()
    {
        var alice = NewUser("alice");
        var pair = await service.AddPairAsync(alice);
        var before = Lines("ReportReceived").Count;

        await FlagAsync(alice, pair[0].Id);
        await FlagAsync(alice, pair[1].Id);
        service.Services.GetRequiredService<ReportReminder>().RunOnce();

        var received = Lines("ReportReceived");
        Assert.Equal(before + 1, received.Count);
        Assert.Equal("A card was reported", received[^1].Message);
        var open = Lines("ReportsOpen")[^1];
        Assert.Equal($"Reports of cards still open: {OpenReports()}", open.Message);
        foreach (var line in new[] { received[^1], open })
        {
            Assert.DoesNotContain(pair[0].Front, line.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pair[0].Back, line.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // The running API can't read across users.
    [Fact]
    public void Api_HasNoReports()
    {
        using var scope = service.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<IReports>());
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task FlagAsync(string user, Guid cardId, string? reason = null)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.PostAsJsonAsync($"/cards/{cardId}/flag", new { reason }, TestContext.Current.CancellationToken);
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
        Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.FlaggedAt != null && card.ReportHandledAt == null).ToList())
            .DistinctBy(card => card.PairId ?? card.Id).Count();

    private Card Stored(Guid id) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Single(card => card.Id == id));

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }
}