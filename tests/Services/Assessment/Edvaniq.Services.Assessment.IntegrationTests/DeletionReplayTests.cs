using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = Seed.Now.AddHours(1);

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, bob, erin) = (NewUser("alice"), NewUser("bob"), NewUser("erin"));
        var ofDocument = await service.AddQuestionAsync(alice);
        var ofTopic = await service.AddQuestionAsync(alice);
        var kept = await service.AddQuestionAsync(alice);
        await service.AddAttemptAsync(ofTopic);
        await service.AddAttemptAsync(await service.AddQuestionAsync(erin));
        await service.AddAttemptAsync(await service.AddQuestionAsync(bob));
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{Guid.NewGuid()}", DeletedAt, true),
            ("document", $"{ofDocument.DocumentId}", DeletedAt, true),
            ("topic", $"{ofTopic.TopicId}", DeletedAt, false));

        await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(3, QuestionsOf(alice).Count);
        Assert.Single(QuestionsOf(erin));
        var lines = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.EndsWith(": 1 listed, 1 deleted, 0 without a choice", line));
        Assert.Equal([kept.Id], QuestionsOf(alice));
        Assert.All(Query(db => OwnedRows.Of(db, erin)), table => Assert.Equal(0, table.Value));
        Assert.Single(QuestionsOf(bob));
        Assert.Equal(1, Query(db => db.Attempts.IgnoreQueryFilters().Count(attempt => attempt.OwnerId == bob)));

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted, 0 without", line));

        var export = await DeletionLists.ExportAsync(service.Services);
        Assert.Contains($"{ofDocument.DocumentId}", export);
        Assert.Contains(DeletedUser.HashOf(erin), export);
        Assert.DoesNotContain(alice, export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(erin, export, StringComparison.OrdinalIgnoreCase);
    }

    private List<Guid> QuestionsOf(string user) =>
        Query(db => db.Questions.IgnoreQueryFilters().Where(question => question.OwnerId == user).Select(question => question.Id).ToList());

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}