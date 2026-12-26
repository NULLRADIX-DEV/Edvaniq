using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Application;

public interface IAccounts
{
    // By the normalized name.
    Task<Account?> FindAsync(string name, CancellationToken cancellationToken);

    Task<Account?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    // By the normalized address.
    Task<Account?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    // A team account by its name, a user account by its address, in any spelling.
    Task<Account?> FindByLoginAsync(string? login, CancellationToken cancellationToken) =>
        AccountEmail.IsEmail(login)
            ? AccountEmail.Normalize(login) is { } email ? FindByEmailAsync(email, cancellationToken) : Task.FromResult<Account?>(null)
            : AccountName.Normalize(login) is { } name ? FindAsync(name, cancellationToken) : Task.FromResult<Account?>(null);

    void Add(Account account);

    void Remove(Account account);

    Task SaveAsync(CancellationToken cancellationToken);

    // Notes the day of a login, false if the account is gone
    Task<bool> MarkUsedAsync(Guid id, DateOnly day, CancellationToken cancellationToken);

    // The user accounts waiting for the operator's approval, oldest confirmation first.
    Task<IReadOnlyList<Account>> AwaitingApprovalAsync(CancellationToken cancellationToken);

    // Locks the row of the account with this normalized address until the open transaction ends, if there is one.
    Task LockByEmailAsync(string email, CancellationToken cancellationToken);

    // Saves, or returns false and keeps nothing if an account with the same name or address came first.
    Task<bool> SaveUnlessTakenAsync(CancellationToken cancellationToken);

    // Saves, or returns false and keeps nothing if a removed account was gone already.
    Task<bool> SaveUnlessGoneAsync(CancellationToken cancellationToken);
}