namespace Edvaniq.Client.Core;

// The name the shell shows the signed-in user, their pseudonym or a team account's name.
public interface IAccountProfile
{
    // Null if there is no name right now, another account key asks again
    Task<string?> NameAsync(string account, CancellationToken cancellationToken = default);

    // The account is gone, its name goes too
    void Forget();
}