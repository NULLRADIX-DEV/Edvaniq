using System.Security.Claims;

using Edvaniq.Client.Core;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace Edvaniq.Client.UI.Shell;

// Whether someone is signed in, as the web host sees it. Asked once, again after every login and logout. The client
// knows nothing about the user beyond that and an opaque key of the account, the token stays with the host. Each answer
// tells the drafts whose they are now and ends the hint about a login that ran out.
public sealed class SessionAuthenticationState(
    IWebSession session, Drafts? drafts = null, SessionWatch? watch = null, PersistentComponentState? prerendered = null)
    : AuthenticationStateProvider
{
    // The web host leaves this in a page it prerendered for nobody (#494).
    public const string NobodySignedIn = "nobody-signed-in";

    public const string AccountClaim = "account";

    private static readonly AuthenticationState SignedOut = new(new ClaimsPrincipal(new ClaimsIdentity()));

    private Task<AuthenticationState>? state;

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        // Nobody signed in shows at once, without a loading page in between.
        if (state is null && prerendered?.TryTakeFromJson<bool>(NobodySignedIn, out var nobody) == true && nobody)
        {
            state = Task.FromResult(Take(null));
            _ = ConfirmAsync(state);
        }

        return state ??= LoadAsync();
    }

    public Task<AuthenticationState> Refresh()
    {
        state = LoadAsync();
        NotifyAuthenticationStateChanged(state);
        return state;
    }

    // The login is over for sure, no need to ask the host.
    public void End()
    {
        state = Task.FromResult(Take(null));
        NotifyAuthenticationStateChanged(state);
    }

    // Another tab may have signed in while the app was loading.
    private async Task ConfirmAsync(Task<AuthenticationState> first)
    {
        var account = await session.AccountAsync();
        if (account is not null && state == first)
        {
            state = Task.FromResult(Take(account));
            NotifyAuthenticationStateChanged(state);
        }
    }

    private async Task<AuthenticationState> LoadAsync() => Take(await session.AccountAsync());

    private AuthenticationState Take(string? account)
    {
        drafts?.Claim(account);
        watch?.Reset();
        return account is null
            ? SignedOut
            : new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(AccountClaim, account)], "session")));
    }
}