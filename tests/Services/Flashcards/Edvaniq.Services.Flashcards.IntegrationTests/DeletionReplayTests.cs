using System.Data.Common;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #546: a restore brings deleted data back, the list takes it out again.
public sealed class DeletionReplayTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = Seed.Now.AddHours(1);

    [Fact]
    public async Task DeletedThings_GoAgain_OthersStay_AndASecondRunFindsNothing()
    {
        var (alice, bob, erin) = (NewUser("alice"), NewUser("bob"), NewUser("erin"));
        var ofDocument = await service.AddGeneratedCardAsync(alice);
        var withOwnCards = await service.AddCardAsync(alice);
        var keepsOwnCards = await service.AddCardAsync(alice);
        var olderMarker = await service.AddCardAsync(alice);
        var untouched = await service.AddGeneratedCardAsync(alice);
        await service.AddCardAsync(erin);
        await service.AddCardAsync(bob);
        await service.AddGeneratedCardAsync(bob);
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(erin), DeletedAt, null),
            ("learning-goal", $"{Guid.NewGuid()}", DeletedAt, true),
            ("document", $"{ofDocument.DocumentId}", DeletedAt, true),
            ("topic", $"{withOwnCards.TopicId}", DeletedAt, true),
            ("topic", $"{keepsOwnCards.TopicId}", DeletedAt, false),
            ("topic", $"{olderMarker.TopicId}", DeletedAt, null));

        await DeletionLists.RepeatAsync(service.Services, list, dryRun: true);

        Assert.Equal(5, CardsOf(alice).Count);
        Assert.Single(CardsOf(erin));
        var lines = await DeletionLists.RepeatAsync(service.Services, list);
        Assert.Equal(
            [
                "document: 1 listed, 1 deleted, 0 without a choice",
                "topic: 3 listed, 3 deleted, 1 without a choice",
                "user: 1 listed, 1 deleted, 0 without a choice",
            ],
            lines.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { keepsOwnCards.Id, olderMarker.Id, untouched.Id }.Order(), CardsOf(alice).Order());
        Assert.Empty(CardsOf(erin));
        Assert.Equal(2, CardsOf(bob).Count);

        Assert.All(await DeletionLists.RepeatAsync(service.Services, list), line => Assert.Contains(" 0 deleted, 0 without", line));
        Assert.Equal(3, CardsOf(alice).Count);

        var export = await DeletionLists.ExportAsync(service.Services);
        Assert.EndsWith("\"choice\":true}", Assert.Single(export.Split('\n'), line => line.Contains($"{withOwnCards.TopicId}")).Trim());
        Assert.Contains($"{ofDocument.DocumentId}", export);
        Assert.DoesNotContain(alice, export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(erin, export, StringComparison.OrdinalIgnoreCase);
    }

    // An event deletes the same topic between the look at the marker and the save
    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task TopicDeletedMeanwhile_DoesNotStopTheList(int cards)
    {
        var alice = NewUser("alice");
        var raced = await service.AddCardAsync(alice);
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
            db.Cards.AddRange(Enumerable.Range(1, cards - 1).Select(_ => Card.Create(Guid.NewGuid(), alice, raced.TopicId, "Frage", "Antwort", Seed.Now)));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var next = await service.AddCardAsync(alice);
        var kept = await service.AddCardAsync(alice);
        var meanwhile = new BeforeFirstMarker(async () =>
        {
            using var scope = service.Services.CreateScope();
            foreach (var card in new[] { raced, next })
            {
                await scope.ServiceProvider.GetRequiredService<IDeletedTopics>()
                    .DeleteAsync(alice, card.TopicId, ownCards: true, Seed.Now, TestContext.Current.CancellationToken);
            }

            await scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<FlashcardsDbContext>(options => options.AddInterceptors(meanwhile))));
        var list = DeletionLists.Of(
            ("topic", $"{raced.TopicId}", DeletedAt, true),
            ("topic", $"{next.TopicId}", DeletedAt, null));

        Assert.Contains("topic: 2 listed, 2 to delete, 1 without a choice", await DeletionLists.RepeatAsync(host.Services, list, dryRun: true));
        Assert.False(meanwhile.Done);
        Assert.Contains("topic: 2 listed, 2 deleted, 1 without a choice", await DeletionLists.RepeatAsync(host.Services, list));

        Assert.True(meanwhile.Done);
        Assert.Equal([kept.Id], CardsOf(alice));
        Assert.Equal(2, Query(db => db.DeletedTopics.IgnoreQueryFilters().Count(topic => topic.OwnerId == alice)));
    }

    // A change holds the second row and wants the first one, the list does it the other way round
    [Theory(Timeout = 60_000)]
    [InlineData("document", "Cards")]
    [InlineData("document", "ReportDecisions")]
    [InlineData("topic", "Cards")]
    public async Task DeadlockWithAnotherChange_DoesNotStopTheList(string kind, string table)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var alice = NewUser("alice");
        var (topic, source) = (Guid.NewGuid(), new CardSource(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9"));
        var kept = await service.AddCardAsync(alice);
        var cards = Enumerable.Range(0, 4).Select(_ => Card.CreateGenerated(Guid.NewGuid(), alice, topic, "Frage", "Antwort", source, Seed.Now)).ToList();
        cards.ForEach(card => card.Flag(Seed.Now));
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.AddRange(cards[..2]);
        db.ReportDecisions.AddRange(cards[2..].Select(card => ReportDecision.Of(card, ReportVerdict.Deleted, Seed.Now)));
        await db.SaveChangesAsync(cancellation);
        var rows = table == "Cards"
            ? await db.Cards.IgnoreQueryFilters().Where(card => card.TopicId == topic).OrderBy(card => card.Id).Select(card => card.Id).ToListAsync(cancellation)
            : await db.ReportDecisions.IgnoreQueryFilters().Where(item => item.OwnerId == alice).OrderBy(item => item.Id).Select(item => item.Id).ToListAsync(cancellation);

        // MySQL ends the smaller transaction, that has to be the one of the list
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        db.Cards.AddRange(Enumerable.Range(0, 20).Select(_ => Card.Create(Guid.NewGuid(), NewUser("bob"), Guid.NewGuid(), "Frage", "Antwort", Seed.Now)));
        await db.SaveChangesAsync(cancellation);
        await LockAsync(rows[1]);

        var deadlocks = new Deadlocks();
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<FlashcardsDbContext>(options => options.AddInterceptors(deadlocks))));
        var list = DeletionLists.Of((kind, $"{(kind == "topic" ? topic : source.DocumentId)}", DeletedAt, true));
        var repeated = Task.Run(() => DeletionLists.RepeatAsync(host.Services, list), cancellation);
        await WaitForLockAsync($"SELECT SQL_BUFFER_RESULT * FROM {table}%", cancellation);
        await LockAsync(rows[0]);
        await transaction.RollbackAsync(cancellation);

        Assert.Contains($"{kind}: 1 listed, 1 deleted, 0 without a choice", await repeated);
        Assert.Equal(1, deadlocks.Count);
        Assert.Equal([kept.Id], CardsOf(alice));
        Assert.Equal(kind == "topic" ? 2 : 0, Query(context => context.ReportDecisions.IgnoreQueryFilters().Count(item => item.OwnerId == alice)));

        Task LockAsync(Guid id) => table == "Cards"
            ? db.Database.ExecuteSqlAsync($"UPDATE Cards SET OwnerId = OwnerId WHERE Id = {id}", cancellation)
            : db.Database.ExecuteSqlAsync($"UPDATE ReportDecisions SET OwnerId = OwnerId WHERE Id = {id}", cancellation);
    }

    // The test user may not read the lock tables, but it sees its own statements
    private async Task WaitForLockAsync(string statement, CancellationToken cancellationToken)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM information_schema.PROCESSLIST WHERE INFO LIKE {statement} AND TIME >= 1").SingleAsync(cancellationToken) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The list never waited for a lock.");
            await Task.Delay(50, cancellationToken);
        }
    }

    private List<Guid> CardsOf(string user) =>
        Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == user).Select(card => card.Id).ToList());

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    private sealed class Deadlocks : DbCommandInterceptor
    {
        private int count;

        public int Count => count;

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is MySqlException { Number: 1213 })
            {
                Interlocked.Increment(ref count);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class BeforeFirstMarker(Func<Task> other) : SaveChangesInterceptor
    {
        public bool Done { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Done && eventData.Context!.ChangeTracker.Entries<DeletedTopic>().Any())
            {
                Done = true;
                await other();
            }

            return result;
        }
    }
}