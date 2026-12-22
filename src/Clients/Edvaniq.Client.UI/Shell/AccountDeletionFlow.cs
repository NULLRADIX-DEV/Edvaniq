using Edvaniq.Client.Core;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace Edvaniq.Client.UI.Shell;

// Outlives the page to catch a late answer. Never holds the password, never lives in the web host.
public sealed class AccountDeletionFlow : IDisposable
{
    public const string DonePath = "konto/loeschung";

    private readonly IAccountDeletion deletion;
    private readonly AuthenticationStateProvider authentication;
    private readonly NavigationManager navigation;
    private string? owner;
    private int attempt;
    private bool unclear;
    private AccountDeletionEnd? end;

    public AccountDeletionFlow(IAccountDeletion deletion, AuthenticationStateProvider authentication, NavigationManager navigation)
    {
        this.deletion = deletion;
        this.authentication = authentication;
        this.navigation = navigation;
        authentication.AuthenticationStateChanged += OnAuthenticationChanged;
    }

    public event Action? Changed;

    public bool Running { get; private set; }

    // What the page has to say about the last try.
    public AccountDeletionOutcome? Last { get; private set; }

    public async Task StartAsync(string password)
    {
        if (Running)
        {
            return;
        }

        Running = true;
        Last = null;
        var mine = ++attempt;
        Changed?.Invoke();

        var account = await AccountAsync();
        if (mine != attempt)
        {
            return;
        }

        owner = account;
        var outcome = await deletion.DeleteAsync(password);

        // A login may just be coming in, the answer must not hit another account.
        if (await AccountAsync() != account || mine != attempt)
        {
            return;
        }

        Running = false;
        Settle(outcome);
        Changed?.Invoke();
    }

    // The user has read it and moves on. An open question stays.
    public void Seen()
    {
        if (!Running && Last?.Result != AccountDeletionResult.Unknown)
        {
            Last = null;
        }
    }

    // Once only, a second visit claims nothing.
    public AccountDeletionEnd? TakeEnd()
    {
        var taken = end;
        end = null;
        return taken;
    }

    public void Dispose() => authentication.AuthenticationStateChanged -= OnAuthenticationChanged;

    private void Settle(AccountDeletionOutcome outcome)
    {
        switch (outcome.Result)
        {
            case AccountDeletionResult.Deleted:
                Finish(AccountDeletionEnd.Deleted);
                break;
            case AccountDeletionResult.SignedOut when unclear:
                // A lost 204 ends the login too, this 401 can mean either.
                Finish(AccountDeletionEnd.Unclear);
                break;
            case AccountDeletionResult.SignedOut:
                // The shell points to the login.
                break;
            case AccountDeletionResult.Unknown:
                unclear = true;
                Last = outcome;
                break;
            case AccountDeletionResult.Refused when unclear:
                Last = outcome with { Result = AccountDeletionResult.Unknown };
                break;
            case AccountDeletionResult.Refused:
                Last = outcome;
                break;
            default:
                unclear = false;
                Last = outcome;
                break;
        }
    }

    private void Finish(AccountDeletionEnd how)
    {
        unclear = false;
        end = how;
        navigation.NavigateTo(DonePath, replace: true);
    }

    private async Task<string?> AccountAsync() => AccountOf(await authentication.GetAuthenticationStateAsync());

    private static string? AccountOf(AuthenticationState state) => state.User.FindFirst(SessionAuthenticationState.AccountClaim)?.Value;

    private void OnAuthenticationChanged(Task<AuthenticationState> state) => _ = ForgetOthersAsync(state);

    private async Task ForgetOthersAsync(Task<AuthenticationState> state)
    {
        if (AccountOf(await state) == owner)
        {
            return;
        }

        attempt++;
        owner = null;
        Running = false;
        unclear = false;
        Last = null;
        end = null;
        Changed?.Invoke();
    }
}

public enum AccountDeletionEnd
{
    Deleted,
    Unclear,
}