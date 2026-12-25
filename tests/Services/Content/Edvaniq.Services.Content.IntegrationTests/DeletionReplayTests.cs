using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime CreatedAt = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DeletedAt = CreatedAt.AddHours(1);

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, bob, erin) = (NewUser("alice"), NewUser("bob"), NewUser("erin"));
        var single = await AddDocumentAsync(alice);
        var ofGoal = await AddDocumentAsync(alice);
        var kept = await AddDocumentAsync(alice);
        await AddDocumentAsync(erin);
        await AddDocumentAsync(bob);
        var outline = TopicOutline.Request(alice, Guid.NewGuid(), "Chemie", "Abitur", 4, false, CreatedAt);
        await SaveAsync(db => db.TopicOutlines.Add(outline));
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{ofGoal.LearningGoalId}", DeletedAt, true),
            ("learning-goal", $"{outline.LearningGoalId}", DeletedAt, false),
            ("document", $"{single.Id}", DeletedAt, true),
            ("topic", $"{Guid.NewGuid()}", DeletedAt, null));

        await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(3, DocumentsOf(alice).Count);
        Assert.Single(DocumentsOf(erin));
        var lines = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(
            [
                "document: 1 listed, 1 deleted, 0 without a choice",
                "learning-goal: 2 listed, 2 deleted, 0 without a choice",
                "user: 1 listed, 1 deleted, 0 without a choice",
            ],
            lines.Order(StringComparer.Ordinal));
        Assert.Equal([kept.Id], DocumentsOf(alice));
        Assert.False(Query(db => db.TopicOutlines.IgnoreQueryFilters().Any(item => item.OwnerId == alice)));
        Assert.All(Query(db => OwnedRows.Of(db, erin)), table => Assert.Equal(0, table.Value));
        Assert.Single(DocumentsOf(bob));
        Assert.True(Announced(single.Id).DeleteOwnCards);

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted, 0 without", line));

        var export = await DeletionLists.ExportAsync(service.Services);
        Assert.Contains($"{ofGoal.LearningGoalId}", export);
        Assert.DoesNotContain(alice, export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(erin, export, StringComparison.OrdinalIgnoreCase);
    }

    // An old event delivered again after the restore makes a row younger than the deletion.
    [Fact]
    public async Task MaterialThatCameBackLate_GoesToo()
    {
        var alice = NewUser("alice");
        var document = await AddDocumentAsync(alice, DeletedAt.AddMinutes(1));

        var lines = await DeletionLists.RepeatAsync(
            service.Services, DeletionLists.Of(("learning-goal", $"{document.LearningGoalId}", DeletedAt, true)));

        Assert.Contains("learning-goal: 1 listed, 1 deleted, 0 without a choice", lines);
        Assert.Empty(DocumentsOf(alice));
    }

    private async Task<Document> AddDocumentAsync(string user, DateTime? createdAt = null)
    {
        var document = Document.Paste(user, Guid.NewGuid(), null, "Licht spaltet Wasser in der Photosynthese.", createdAt ?? CreatedAt);
        await SaveAsync(db =>
        {
            db.Documents.Add(document);
            db.Sections.AddRange(document.Split());
        });
        return document;
    }

    private List<Guid> DocumentsOf(string user) =>
        Query(db => db.Documents.IgnoreQueryFilters().Where(document => document.OwnerId == user).Select(document => document.Id).ToList());

    private DocumentDeleted Announced(Guid documentId) =>
        Query(db => db.Set<OutboxMessage>().Where(message => message.Payload.Contains(documentId.ToString())).ToList())
            .Where(message => message.Subject == EventRoute.For(typeof(DocumentDeleted)).Subject)
            .Select(message => JsonSerializer.Deserialize<DocumentDeleted>(message.Payload, JsonSerializerOptions.Web)!)
            .Single();

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task SaveAsync(Action<ContentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }
}