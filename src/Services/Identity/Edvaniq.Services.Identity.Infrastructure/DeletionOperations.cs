using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Identity.Infrastructure;

internal sealed class DeletionOperations(IdentityDbContext db, IOptions<DeletionOptions> options, TimeProvider time) : IDeletionOperations
{
    public void Start(Guid accountId, DeletionTrigger trigger)
    {
        var userId = accountId.ToString("D");
        db.DeletionOperations.Add(DeletionOperation.Start(
            userId, DeletedUser.HashOf(userId), time.GetUtcNow().UtcDateTime, trigger, options.Value.Services.Keys));
    }

    public IReadOnlyList<DeletionOperation> List() =>
        db.DeletionOperations.AsNoTracking()
            .Include(operation => operation.Confirmations)
            .OrderBy(operation => operation.CompletedAt != null)
            .ThenBy(operation => operation.RequestedAt)
            .ToList();
}

public sealed class DeletionOptions
{
    public const string Section = "Deletion";

    // Every service with user data and its address, checked by DeletionServicesTests.
    public Dictionary<string, string> Services { get; set; } = new(StringComparer.Ordinal);
}