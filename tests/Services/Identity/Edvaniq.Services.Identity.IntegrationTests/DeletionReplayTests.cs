using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #546: a restore brings deleted accounts back, the list takes them out again.
public sealed class DeletionReplayTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    [Fact]
    public async Task DeletedAccount_GoesAgain_OthersStay_AndASecondRunFindsNothing()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (alice, name) = await AddAccountAsync(identity);
        var (bob, _) = await AddAccountAsync(identity);
        var list = DeletionLists.Of(
            ("user", DeletedUser.HashOf(alice), DateTime.UtcNow.AddSeconds(1), null),
            ("user", DeletedUser.HashOf($"{Guid.NewGuid()}"), DateTime.UtcNow, null),
            ("learning-goal", $"{Guid.NewGuid()}", DateTime.UtcNow, true),
            ("document", $"{Guid.NewGuid()}", DateTime.UtcNow, null),
            ("topic", $"{Guid.NewGuid()}", DateTime.UtcNow, null));

        Assert.Equal(
            ["user: 2 listed, 1 to delete, 0 without a choice"],
            await DeletionLists.RepeatAsync(identity.Services, list, dryRun: true));
        Assert.True(Exists(identity, alice));

        Assert.Equal(
            ["user: 2 listed, 1 deleted, 0 without a choice"],
            await DeletionLists.RepeatAsync(identity.Services, list));
        Assert.False(Exists(identity, alice));
        Assert.True(Exists(identity, bob));
        Assert.Equal(1, Announced(identity, alice));

        Assert.Equal(
            ["user: 2 listed, 0 deleted, 0 without a choice"],
            await DeletionLists.RepeatAsync(identity.Services, list));
        Assert.Equal(1, Announced(identity, alice));

        var export = await DeletionLists.ExportAsync(identity.Services);
        Assert.Contains(DeletedUser.HashOf(alice), export);
        Assert.DoesNotContain(alice, export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(name, export, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(string UserId, string Name)> AddAccountAsync(IdentityFactory identity)
    {
        var name = $"team{Guid.NewGuid():N}"[..20];
        var (_, output, _) = await identity.SetAccountAsync(name, "a long enough password");
        return (output.Trim().Split(' ')[^1], name);
    }

    private static bool Exists(IdentityFactory identity, string userId) =>
        Query(identity, db => db.Accounts.Any(account => account.Id == Guid.Parse(userId)));

    private static int Announced(IdentityFactory identity, string userId)
    {
        var subject = EventRoute.For(typeof(UserDeleted)).Subject;
        return Query(identity, db => db.Set<OutboxMessage>().Count(message => message.Subject == subject && message.Payload.Contains(userId)));
    }

    private static T Query<T>(IdentityFactory identity, Func<IdentityDbContext, T> query)
    {
        using var scope = identity.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }
}