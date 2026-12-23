using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// Else deleting the work in time makes every generation free
internal static class OpenCharges
{
    // Read before the change tracker is cleared
    public static IReadOnlyList<GenerationCharge> Of(ContentDbContext db) =>
        [.. db.ChangeTracker.Entries<GenerationCharge>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity)];

    // Nothing may stay of a deleted account
    public static async Task SaveAsync(ContentDbContext db, IReadOnlyList<GenerationCharge> charges, CancellationToken cancellationToken)
    {
        if (charges.Count == 0)
        {
            return;
        }

        var hash = DeletedUser.HashOf(charges[0].OwnerId);
        if (await db.Set<DeletedUser>().AnyAsync(user => user.Hash == hash, cancellationToken))
        {
            return;
        }

        db.GenerationCharges.AddRange(charges);
        await db.SaveChangesAsync(cancellationToken);
    }
}