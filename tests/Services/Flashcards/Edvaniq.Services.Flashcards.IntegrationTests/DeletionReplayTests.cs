using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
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

    private List<Guid> CardsOf(string user) =>
        Query(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == user).Select(card => card.Id).ToList());

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }
}