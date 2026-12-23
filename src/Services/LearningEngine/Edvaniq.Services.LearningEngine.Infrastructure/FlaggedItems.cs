using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

// No current user in a consumer, the owner comes from the event
internal sealed class FlaggedItems(LearningEngineDbContext db) : IFlaggedItems
{
    public Task<FlaggedItem?> FindAsync(string ownerId, Guid itemId, CancellationToken cancellationToken) =>
        db.FlaggedItems.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .SingleOrDefaultAsync(item => item.OwnerId == ownerId && item.ItemId == itemId, cancellationToken);

    public void Add(FlaggedItem item) => db.FlaggedItems.Add(item);
}