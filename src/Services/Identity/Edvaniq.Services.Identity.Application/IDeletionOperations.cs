using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

public interface IDeletionOperations
{
    // Saved together with the deletion of the account.
    void Start(Guid accountId, DeletionTrigger trigger);

    // Open ones first, each group oldest first.
    IReadOnlyList<DeletionOperation> List();
}

public interface IDeletionConfirmations
{
    // True once the service has also looked for leftovers. Throws without a clear answer.
    Task<bool> IsConfirmedAsync(string service, string userHash, CancellationToken cancellationToken);
}