namespace Edvaniq.BuildingBlocks.Application;

// Users this service has deleted (UserDeleted). The token check asks it, so a token issued before the deletion stops
// working here too (docs/tokens.md#gültigkeit).
public interface IDeletedUsers
{
    bool IsDeleted(string userId);

    // By the hash a service keeps of a deleted user, null if it knows no such deletion.
    DeletedUserState? Find(string hash);
}

// Swept once the service has looked for leftovers a second time.
public sealed record DeletedUserState(DateTime DeletedAt, bool Swept);