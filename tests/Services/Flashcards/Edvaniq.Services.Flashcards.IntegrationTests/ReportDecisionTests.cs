using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using CardRating = Edvaniq.Services.Flashcards.Domain.CardRating;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #478: the team releases a flagged card or deletes it.
public sealed class ReportDecisionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Subject = EventRoute.For(typeof(ItemFlagged)).Subject;

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Release_SendsTheReleaseOnce_AndRecordsTheDecision()
    {
        var card = await service.AddGeneratedCardAsync(_alice);
        await FlagAsync(card.Id, "wrong");
        var flaggedAt = Stored(card.Id)!.FlaggedAt!.Value;

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "release", $"{card.Id}");

        Assert.Equal((ReportCommand.Ok, $"released {card.Id:D}", ""), (exitCode, output.Trim(), error));
        Assert.Equal((null, null), (Stored(card.Id)!.FlaggedAt, Stored(card.Id)!.ReportReason));
        var decision = Assert.Single(Decisions(card.Id));
        Assert.Equal(
            (_alice, ReportVerdict.Released, ReportReason.Wrong, flaggedAt),
            (decision.OwnerId, decision.Verdict, decision.Reason, decision.FlaggedAt));
        var release = Assert.Single(Sent(card.Id), sent => sent.ReleasedAt is not null);
        Assert.Equal(
            new ItemFlagged(_alice, card.Id, card.TopicId, flaggedAt, decision.DecidedAt),
            release);
        Assert.True(release.ReleasedAt > release.FlaggedAt);
        Assert.DoesNotContain($"{card.Id:D}", (await service.RunReportsAsync("reports", "list")).Output, StringComparison.Ordinal);
    }

    // The user's own card too, the team just never reads it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleasedCard_IsBackInTheCardList_AndDue_WithItsHistory(bool own)
    {
        var card = own ? await service.AddCardAsync(_alice) : await service.AddGeneratedCardAsync(_alice);
        await service.AddKnownTopicAsync(_alice, card.TopicId);
        await ChangeAsync(card.Id, (stored, _) => stored.Review(CardRating.Again, Seed.Now));
        await FlagAsync(card.Id);
        using var client = Client();
        Assert.Equal((HttpStatusCode.NotFound, 0), (await StatusAsync(client, card.Id), await DueAsync(client)));
        Assert.Empty(await ListAsync(client, card.TopicId));

        await service.RunReportsAsync("reports", "release", $"{card.Id}");

        Assert.Equal((HttpStatusCode.OK, 1), (await StatusAsync(client, card.Id), await DueAsync(client)));
        Assert.Equal([card.Id], await ListAsync(client, card.TopicId));
        Assert.Equal((1, StudyDayOfSeed), (Stored(card.Id)!.ReviewCount, Stored(card.Id)!.DueOn));
    }

    [Fact]
    public async Task Release_LeavesAPauseOfTheUser()
    {
        var card = await service.AddGeneratedCardAsync(_alice);
        await service.AddKnownTopicAsync(_alice, card.TopicId);
        await ChangeAsync(card.Id, (stored, _) => stored.SetSuspended(true));
        await FlagAsync(card.Id);

        await service.RunReportsAsync("reports", "release", $"{card.Id}");

        Assert.True(Stored(card.Id)!.Suspended);
        using var client = Client();
        Assert.Equal(0, await DueAsync(client));
    }

    [Fact]
    public async Task EitherId_ReleasesBothDirections_WithOneEventEach()
    {
        var pair = await service.AddPairAsync(_alice);
        await FlagAsync(pair[0].Id);
        var version = Stored(pair[0].Id)!.Version;

        var result = await service.RunReportsAsync("reports", "release", $"{pair[1].Id}");

        Assert.Equal(ReportCommand.Ok, result.ExitCode);
        Assert.All(pair, card =>
        {
            Assert.Equal((null, version + 1), (Stored(card.Id)!.FlaggedAt, Stored(card.Id)!.Version));
            Assert.Single(Sent(card.Id), sent => sent.ReleasedAt is not null);
            Assert.Single(Decisions(card.Id));
        });
    }

    [Fact]
    public async Task FlaggedAgainAfterARelease_IsOpenAgain_AndItsFlagIsTheLatest()
    {
        var card = await service.AddGeneratedCardAsync(_alice);
        await FlagAsync(card.Id, "wrong");
        await service.RunReportsAsync("reports", "release", $"{card.Id}");

        await FlagAsync(card.Id, "inappropriate");

        Assert.Contains($"{card.Id:D}", (await service.RunReportsAsync("reports", "list")).Output, StringComparison.Ordinal);
        Assert.Equal(ReportReason.Inappropriate, Stored(card.Id)!.ReportReason);
        Assert.Equal(3, Sent(card.Id).Count);
        Assert.Null(Sent(card.Id).MaxBy(sent => sent.ReleasedAt ?? sent.FlaggedAt)!.ReleasedAt);
    }

    // A release in the future stands for a clock set back since.
    [Fact]
    public async Task FlagAfterARelease_IsLater_EvenWhenTheClockWasSetBack()
    {
        var card = await service.AddGeneratedCardAsync(_alice);
        await FlagAsync(card.Id);
        var releasedAt = await ReleaseInTheFutureAsync(card.Id);

        await FlagAsync(card.Id);

        Assert.True(Stored(card.Id)!.FlaggedAt > releasedAt);
        Assert.Equal(Stored(card.Id)!.FlaggedAt, Sent(card.Id).Max(sent => sent.FlaggedAt));
    }

    [Fact]
    public async Task ReleasedTwice_SendsTheSameTimesAgain_AndDecidesNothingNew()
    {
        var pair = await service.AddPairAsync(_alice);
        await FlagAsync(pair[0].Id);
        await service.RunReportsAsync("reports", "release", $"{pair[0].Id}");

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "release", $"{pair[0].Id}");

        Assert.Equal((ReportCommand.Ok, $"already released, sent again {pair[0].Id:D}", ""), (exitCode, output.Trim(), error));
        Assert.All(pair, card =>
        {
            var releases = Sent(card.Id).Where(sent => sent.ReleasedAt is not null).ToList();
            Assert.Equal(2, releases.Count);
            Assert.Equal(releases[0], releases[1]);
            Assert.Single(Decisions(card.Id));
        });
    }

    [Fact]
    public async Task Delete_TakesTheCardWithItsAnswers_AndSendsNothing()
    {
        var (card, kept) = (await service.AddGeneratedCardAsync(_alice), await service.AddGeneratedCardAsync(_alice));
        await ChangeAsync(card.Id, (stored, db) => db.Answers.Add(Answer.Give(stored, CardRating.Good, 1200, null, Seed.Now)));
        await FlagAsync(card.Id, "inappropriate");

        var (exitCode, output, error) = await service.RunReportsAsync("reports", "delete", $"{card.Id}");

        Assert.Equal((ReportCommand.Ok, $"deleted {card.Id:D}", ""), (exitCode, output.Trim(), error));
        Assert.Null(Stored(card.Id));
        Assert.NotNull(Stored(kept.Id));
        Assert.Equal(0, Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.CardId == card.Id)));
        Assert.Null(Assert.Single(Sent(card.Id)).ReleasedAt);
        var decision = Assert.Single(Decisions(card.Id));
        Assert.Equal((_alice, ReportVerdict.Deleted, ReportReason.Inappropriate), (decision.OwnerId, decision.Verdict, decision.Reason));
    }

    [Fact]
    public async Task Delete_RefusesWhatTheUserWrote_AndReleaseStillWorks()
    {
        var own = await service.AddCardAsync(_alice);
        var changed = await service.AddGeneratedCardAsync(_alice, changedFront: "Meine Frage");
        var pair = await service.AddPairAsync(_alice);

        foreach (var id in new[] { own.Id, changed.Id, pair[0].Id })
        {
            await FlagAsync(id);

            var (exitCode, output, error) = await service.RunReportsAsync("reports", "delete", $"{id}");

            Assert.Equal((ReportCommand.Refused, "", $"written by the user, it can only be released: {id:D}"), (exitCode, output, error.Trim()));
            Assert.NotNull(Stored(id)!.FlaggedAt);
            Assert.Empty(Decisions(id));
            Assert.Equal(ReportCommand.Ok, (await service.RunReportsAsync("reports", "release", $"{id}")).ExitCode);
        }
    }

    // A redelivery and the team's resend look the same from here.
    [Fact]
    public async Task DeletedCard_DoesNotComeBack_WhenItsMessageComesAgain()
    {
        var (topic, document) = (Guid.NewGuid(), Guid.NewGuid());
        var (deleted, kept) = (Item(document), Item(document));
        await DeliverAsync(new ItemsGenerated(_alice, document, 0, [deleted], topic));
        await FlagAsync(deleted.ItemId);
        await service.RunReportsAsync("reports", "delete", $"{deleted.ItemId}");

        await DeliverAsync(new ItemsGenerated(_alice, document, 0, [deleted, kept], topic));

        Assert.Equal([kept.ItemId], Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == _alice).Select(card => card.Id).ToList()));
    }

    [Fact]
    public async Task Decisions_AreForgottenAfterThirtyDays_OpenReportsStay()
    {
        var (old, deleted, recent, open) = (
            await service.AddGeneratedCardAsync(_alice), await service.AddGeneratedCardAsync(_alice),
            await service.AddGeneratedCardAsync(_alice), await service.AddGeneratedCardAsync(_alice));
        foreach (var (card, command) in new[] { (old, "release"), (deleted, "delete"), (recent, "release") })
        {
            await FlagAsync(card.Id);
            await service.RunReportsAsync("reports", command, $"{card.Id}");
        }

        await FlagAsync(open.Id);
        var limit = DateTime.UtcNow.AddDays(-ReportDecision.RetentionDays);
        await DecidedAtAsync(old.Id, limit.AddHours(-1));
        await DecidedAtAsync(deleted.Id, limit.AddHours(-1));
        await DecidedAtAsync(recent.Id, limit.AddHours(1));

        service.Services.GetRequiredService<ReportDecisionRetention>().RunOnce();

        Assert.Empty(Decisions(old.Id));
        Assert.Empty(Decisions(deleted.Id));
        Assert.Single(Decisions(recent.Id));
        Assert.NotNull(Stored(open.Id)!.FlaggedAt);
        await FlagAsync(old.Id);
        Assert.NotNull(Stored(old.Id)!.FlaggedAt);
    }

    [Fact]
    public async Task DeletedMistakeCard_StaysAwayAfterThirtyDays_WithoutReasonAndTimes()
    {
        var (answer, id) = await DeletedMistakeAsync();
        await DecidedAtAsync(id, DateTime.UtcNow.AddDays(-ReportDecision.RetentionDays).AddHours(-1));

        // Twice, the emptied row must survive the next round too
        service.Services.GetRequiredService<ReportDecisionRetention>().RunOnce();
        service.Services.GetRequiredService<ReportDecisionRetention>().RunOnce();

        var left = Assert.Single(Decisions(id));
        Assert.Equal((answer.Question, answer.Document), (left.QuestionId, left.DocumentId));
        Assert.Equal((null, null, null), (left.Reason, left.FlaggedAt, left.DecidedAt));
        Assert.Equal(HttpStatusCode.Conflict, await SaveAsync(answer.Id));
    }

    [Fact]
    public async Task DeletedMistakeCard_IsForgottenWithItsDocument_AndStillStaysAway()
    {
        var (answer, id) = await DeletedMistakeAsync();
        var (_, other) = await DeletedMistakeAsync();

        await DeliverAsync(new DocumentDeleted(_alice, answer.Document));

        Assert.Empty(Decisions(id));
        Assert.Single(Decisions(other));
        Assert.Equal(HttpStatusCode.NotFound, await SaveAsync(answer.Id));
    }

    [Fact]
    public async Task DeletedMistakeCard_CannotBeSavedAgain()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        using var client = Client();
        using var saved = await client.PostAsJsonAsync("/cards/from-answer", new { answerId = answer.Id }, Cancel);
        var id = (await saved.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("card").GetProperty("id").GetGuid();
        await FlagAsync(id);
        await service.RunReportsAsync("reports", "delete", $"{id}");

        using var again = await client.PostAsJsonAsync("/cards/from-answer", new { answerId = answer.Id }, Cancel);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var problem = await again.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(
            ("removed", "Diese Karte wurde nach deiner Meldung entfernt. Sie lässt sich nicht neu anlegen."),
            (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString()));
        Assert.Null(Stored(id));
    }

    [Theory]
    [InlineData("release")]
    [InlineData("delete")]
    public async Task WithoutAnOpenReport_TheDecisionIsRefused_AndChangesNothing(string command)
    {
        var (unflagged, deleted, handled) =
            (await service.AddGeneratedCardAsync(_alice), await service.AddGeneratedCardAsync(_alice), await service.AddGeneratedCardAsync(_alice));
        await FlagAsync(deleted.Id);
        await service.RunReportsAsync("reports", "delete", $"{deleted.Id}");
        await FlagAsync(handled.Id);
        await MarkHandledAsync(handled.Id);

        foreach (var id in new[] { Guid.NewGuid(), unflagged.Id, deleted.Id, handled.Id })
        {
            var (exitCode, output, error) = await service.RunReportsAsync("reports", command, $"{id}");

            Assert.Equal((ReportCommand.Refused, "", $"no open report {id:D}"), (exitCode, output, error.Trim()));
        }

        Assert.All(new[] { unflagged.Id, handled.Id }, id => Assert.NotNull(Stored(id)));
        Assert.Single(Decisions(deleted.Id));
        Assert.Empty(Decisions(handled.Id));
    }

    [Fact]
    public async Task DecisionsAtOnce_OnlyOneCounts()
    {
        var card = await service.AddGeneratedCardAsync(_alice);
        await FlagAsync(card.Id);

        var results = await Task.WhenAll(
            new[] { "release", "delete", "release", "delete" }.Select(command => service.RunReportsAsync("reports", command, $"{card.Id}")));

        Assert.DoesNotContain(results, result => result.ExitCode == ReportCommand.Failed);
        Assert.Single(results, result => result.Output.StartsWith("released", StringComparison.Ordinal) || result.Output.StartsWith("deleted", StringComparison.Ordinal));
        var released = Assert.Single(Decisions(card.Id)).Verdict == ReportVerdict.Released;
        Assert.Equal(released, Stored(card.Id) is not null);
        Assert.Equal(released ? 1 : 0, Sent(card.Id).Where(sent => sent.ReleasedAt is not null).Distinct().Count());
    }

    private static DateOnly StudyDayOfSeed => SharedKernel.StudyDay.Of(Seed.Now);

    private static GeneratedItem Item(Guid documentId) =>
        new(Guid.NewGuid(), ItemKind.Card, documentId, Guid.NewGuid(), "simulated", "questions-9", null, new GeneratedCard("Was spaltet Licht?", "Wasser"));

    private async Task<(AssessmentStub.Answered Answer, Guid Card)> DeletedMistakeAsync()
    {
        var answer = service.Assessment.AddAnswer(_alice);
        Assert.Equal(HttpStatusCode.Created, await SaveAsync(answer.Id));
        var id = Query(db => db.Cards.IgnoreQueryFilters().Single(card => card.QuestionId == answer.Question).Id);
        await FlagAsync(id, "wrong");
        Assert.Equal(ReportCommand.Ok, (await service.RunReportsAsync("reports", "delete", $"{id}")).ExitCode);
        return (answer, id);
    }

    private async Task<HttpStatusCode> SaveAsync(Guid answerId)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/cards/from-answer", new { answerId }, Cancel);
        return response.StatusCode;
    }

    private async Task DecidedAtAsync(Guid itemId, DateTime decidedAt)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().ReportDecisions.IgnoreQueryFilters()
            .Where(decision => decision.ItemId == itemId)
            .ExecuteUpdateAsync(update => update.SetProperty(decision => decision.DecidedAt, decidedAt), Cancel);
    }

    private async Task FlagAsync(Guid cardId, string? reason = null)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync($"/cards/{cardId}/flag", new { reason }, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid cardId)
    {
        using var response = await client.GetAsync($"/cards/{cardId}", Cancel);
        return response.StatusCode;
    }

    private static async Task<List<Guid>> ListAsync(HttpClient client, Guid topicId) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/cards?topicId={topicId}", Cancel)).GetProperty("cards").EnumerateArray()
            .Select(card => card.GetProperty("id").GetGuid())];

    private static async Task<int> DueAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/cards/due", Cancel)).GetProperty("topics").EnumerateArray()
            .Sum(topic => topic.GetProperty("dueCards").GetInt32());

    private async Task ChangeAsync(Guid cardId, Action<Card, FlashcardsDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        var card = await db.Cards.IgnoreQueryFilters().SingleAsync(card => card.Id == cardId, Cancel);
        change(card, db);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<DateTime> ReleaseInTheFutureAsync(Guid cardId)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        var card = await db.Cards.IgnoreQueryFilters().SingleAsync(card => card.Id == cardId, Cancel);
        var decision = ReportDecision.Of(card, ReportVerdict.Released, DateTime.UtcNow.AddHours(1));
        db.ReportDecisions.Add(decision);
        card.Release();
        await db.SaveChangesAsync(Cancel);
        return decision.DecidedAt!.Value;
    }

    // Like the old reports done left it.
    private async Task MarkHandledAsync(Guid cardId)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().Cards.IgnoreQueryFilters()
            .Where(card => card.Id == cardId)
            .ExecuteUpdateAsync(update => update.SetProperty(card => card.ReportHandledAt, Seed.Now), Cancel);
    }

    private async Task DeliverAsync<T>(T integrationEvent)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null),
            Cancel);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The cards were not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private Card? Stored(Guid id) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(card => card.Id == id));

    private List<ReportDecision> Decisions(Guid itemId) =>
        Query(db => db.ReportDecisions.IgnoreQueryFilters().AsNoTracking().Where(decision => decision.ItemId == itemId).ToList());

    private List<ItemFlagged> Sent(Guid cardId) =>
        [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == Subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemFlagged>(payload, JsonSerializerOptions.Web)!)
            .Where(sent => sent.ItemId == cardId)];

    private HttpClient Client()
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(_alice));
        return client;
    }

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }
}