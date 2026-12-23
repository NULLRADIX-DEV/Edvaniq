using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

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

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "list");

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

        var output = (await service.RunReportsAsync("reports", "list")).Output;

        Assert.Contains($"  front: {front} [2J", output, StringComparison.Ordinal);
        Assert.Contains($"  back: {back}{Environment.NewLine}  made by: simulated, questions-9", output, StringComparison.Ordinal);
        Assert.Matches($"card {edited.Id:D} flagged .* UTC, reason: not given, written by the user, text not shown", output);
        Assert.DoesNotContain(changed, output, StringComparison.Ordinal);
        Assert.DoesNotContain($"{back} zwei", output, StringComparison.Ordinal);
        Assert.DoesNotContain(alice, output, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("release", "released")]
    [InlineData("delete", "deleted")]
    public async Task MistakeCard_IsListedWithItsText_AndCanBeDecided(string command, string said)
    {
        var alice = NewUser("alice");
        var (front, back, explanation) = ($"Frage {Guid.NewGuid():N}", $"Antwort {Guid.NewGuid():N}", $"Weil {Guid.NewGuid():N}");
        var card = await service.AddMistakeCardAsync(alice, front, back, explanation);
        await FlagAsync(alice, card.Id, "wrong");

        var listed = (await service.RunReportsAsync("reports", "list")).Output;
        var decided = await service.RunReportsAsync("reports", command, $"{card.Id:D}");

        string[] lines = [$"  front: {front}", $"  back: {back}", $"  explanation: {explanation}", "  made by: simulated, questions-9"];
        Assert.Contains(string.Join(Environment.NewLine, lines), listed, StringComparison.Ordinal);
        Assert.DoesNotContain(alice, listed, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((ReportCommand.Ok, $"{said} {card.Id:D}{Environment.NewLine}", ""), decided);
        Assert.DoesNotContain($"{card.Id:D}", (await service.RunReportsAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BothDirections_AreOneReport()
    {
        var alice = NewUser("alice");
        var pair = await service.AddPairAsync(alice);
        await FlagAsync(alice, pair[0].Id);
        var listed = pair.Min(card => card.Id);

        var output = (await service.RunReportsAsync("reports", "list")).Output;

        Assert.Contains($"{listed:D}", output, StringComparison.Ordinal);
        Assert.DoesNotContain($"{pair.Single(card => card.Id != listed).Id:D}", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("reports")]
    [InlineData("reports", "release")]
    [InlineData("reports", "delete", "not-a-guid")]
    [InlineData("reports", "done", "0d3f7a52-6a0e-4c4e-9a53-0c1c5b7c2f10")]
    [InlineData("reports", "list", "all")]
    public async Task OtherArguments_PrintTheUsage(params string[] args)
    {
        var (exitCode, output, error) = await service.RunReportsAsync(args);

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