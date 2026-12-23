using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = Seed.Now.AddHours(1);

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, bob, erin) = (NewUser("alice"), NewUser("bob"), NewUser("erin"));
        var answered = await service.AddRecordAsync(alice);
        var kept = await service.AddRecordAsync(alice);
        await service.AddRecordAsync(erin);
        await service.AddRecordAsync(bob);
        var (carried, introduced, rated, known, flagged) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SaveAsync(db =>
        {
            db.MasteryCarries.Add(MasteryCarry.Fold(null, alice, carried, [answered], null));
            db.TopicIntroductions.Add(TopicIntroduction.Create(alice, introduced, Guid.NewGuid(), Seed.Now));
            db.SelfAssessments.Add(SelfAssessment.Create(alice, rated, 4, Seed.Now));
            db.KnownTopics.Add(KnownTopic.Create(alice, known, Guid.Empty, hidden: false));
            db.FlaggedItems.Add(FlaggedItem.Create(alice, Guid.NewGuid(), flagged, Seed.Now));
        });
        Guid[] topics = [answered.TopicId, carried, introduced, rated, known, flagged];
        var list = DeletionLists.Of(
        [
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{Guid.NewGuid()}", DeletedAt, true),
            ("document", $"{Guid.NewGuid()}", DeletedAt, true),
            .. topics.Select(topic => ("topic", $"{topic}", DeletedAt, (bool?)false)),
        ]);
        var before = Query(db => OwnedRows.Of(db, alice));

        await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(before, Query(db => OwnedRows.Of(db, alice)));
        var lines = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(
            [
                "topic: 6 listed, 6 deleted, 0 without a choice",
                "user: 1 listed, 1 deleted, 0 without a choice",
            ],
            lines.Order(StringComparer.Ordinal));
        Assert.Equal(kept.AnswerId, Query(db => db.LearningRecords.IgnoreQueryFilters().Single(record => record.OwnerId == alice).AnswerId));
        Assert.All(
            Query(db => OwnedRows.Of(db, alice)).Where(table => table.Key is not ("LearningRecord" or "DeletedTopic")),
            table => Assert.Equal(0, table.Value));
        Assert.All(Query(db => OwnedRows.Of(db, erin)), table => Assert.Equal(0, table.Value));
        Assert.Equal(1, Query(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == bob)));

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted, 0 without", line));

        var export = await DeletionLists.ExportAsync(service.Services);
        Assert.All(topics, topic => Assert.Contains($"{topic}", export));
        Assert.DoesNotContain(alice, export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(erin, export, StringComparison.OrdinalIgnoreCase);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private async Task SaveAsync(Action<LearningEngineDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>());
    }
}