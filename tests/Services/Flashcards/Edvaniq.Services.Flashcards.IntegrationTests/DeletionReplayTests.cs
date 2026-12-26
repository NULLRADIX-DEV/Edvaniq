using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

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

    private List<Guid> CardsOf(string user) =>
        Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == user).Select(card => card.Id).ToList());

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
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