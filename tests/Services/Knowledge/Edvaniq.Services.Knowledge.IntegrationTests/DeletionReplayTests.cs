using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Domain;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = Seed.Now.AddHours(1);

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, bob, erin) = (NewUser("alice"), NewUser("bob"), NewUser("erin"));
        var goal = await AddTopicAsync(alice);
        var document = await AddTopicAsync(alice);
        var kept = await AddTopicAsync(alice);
        await AddTopicAsync(erin);
        await AddTopicAsync(bob);
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{goal.LearningGoalId}", DeletedAt, true),
            ("document", $"{document.DocumentId}", DeletedAt, null),
            ("topic", $"{document.Id}", DeletedAt, false));
        var before = (Rows(alice), Rows(erin), OfBob: Rows(bob));

        var planned = await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(before, (Rows(alice), Rows(erin), Rows(bob)));
        var done = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(planned.Select(line => line.Replace("to delete", "deleted")), done);
        Assert.Equal(
            [
                "document: 1 listed, 1 deleted, 1 without a choice",
                "learning-goal: 1 listed, 1 deleted, 0 without a choice",
                "user: 1 listed, 1 deleted, 0 without a choice",
            ],
            done.Order(StringComparer.Ordinal));
        Assert.Equal([kept.Id], TopicsOf(alice));
        Assert.Empty(TopicsOf(erin));
        Assert.Equal(before.OfBob, Rows(bob));

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted, 0 without", line));
        Assert.Equal(before.OfBob, Rows(bob));
    }

    // The export after it names the same things, with the choice, and nobody.
    [Fact]
    public async Task Export_NamesTheDeletions_ButNoUser()
    {
        var (alice, erin) = (NewUser("alice"), NewUser("erin"));
        var goal = await AddTopicAsync(alice);
        var document = await AddTopicAsync(alice);
        await AddTopicAsync(erin);
        await DeletionLists.RepeatAsync(service.Services, DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{goal.LearningGoalId}", DeletedAt, true),
            ("document", $"{document.DocumentId}", DeletedAt, false)));

        var list = await DeletionLists.ExportAsync(service.Services);

        var lines = list.Split('\n');
        Assert.Single(lines, line => line.Contains(DeletedUser.HashOf(erin)));
        Assert.EndsWith("\"choice\":true}", Assert.Single(lines, line => line.Contains($"{goal.LearningGoalId}")).Trim());
        Assert.EndsWith("\"choice\":false}", Assert.Single(lines, line => line.Contains($"{document.DocumentId}")).Trim());
        Assert.DoesNotContain(alice, list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(erin, list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Zelle", list, StringComparison.OrdinalIgnoreCase);
    }

    // An old event delivered again after the restore makes a row younger than the deletion.
    [Fact]
    public async Task TopicsThatCameBackLate_GoToo()
    {
        var alice = NewUser("alice");
        var topic = await AddTopicAsync(alice, DeletedAt.AddMinutes(1));

        var lines = await DeletionLists.RepeatAsync(
            service.Services, DeletionLists.Of(("learning-goal", $"{topic.LearningGoalId}", DeletedAt, true)));

        Assert.Contains("learning-goal: 1 listed, 1 deleted, 0 without a choice", lines);
        Assert.Empty(TopicsOf(alice));
    }

    // With a section and a term, in a goal and a document of its own.
    private async Task<Topic> AddTopicAsync(string user, DateTime? createdAt = null)
    {
        var topic = Topic.Create(user, Guid.NewGuid(), "Zelle", createdAt ?? Seed.Now, Guid.NewGuid());
        await SaveAsync(db =>
        {
            db.Topics.Add(topic);
            db.TopicSets.Add(TopicSet.Of(user, topic.LearningGoalId, Seed.Now));
            db.TopicSections.Add(topic.AssignSection(topic.DocumentId!.Value, Guid.NewGuid()));
        });
        return topic;
    }

    private List<Guid> TopicsOf(string user) =>
        Query(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.Id).ToList());

    private string Rows(string user) => string.Join(", ", Query(db => OwnedRows.Of(db, user)));

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task SaveAsync(Action<KnowledgeDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
    }
}