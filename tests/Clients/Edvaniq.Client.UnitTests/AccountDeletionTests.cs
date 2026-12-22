using System.Reflection;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #536: the way to delete the own account and what the page may claim after each answer.
public sealed class AccountDeletionTests : BunitContext
{
    private const string Password = "mein geheimes passwort";

    private readonly FakeAccountDeletion deletion = new();
    private readonly FakeWebSession session = new() { SignedIn = true };
    private readonly SessionWatch watch = new();
    private readonly Drafts drafts = new();
    private readonly FakeAccountProfile profile = new("Lernfuchs");
    private readonly SessionAuthenticationState state;
    private readonly BunitAuthorizationContext authorization;

    public AccountDeletionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        authorization = AddAuthorization();
        state = new SessionAuthenticationState(session, drafts, watch);
        Services.AddSingleton<AuthenticationStateProvider>(state);
        Services.AddSingleton<IAccountDeletion>(deletion);
        Services.AddSingleton<IAccountProfile>(profile);
        Services.AddSingleton<IDailyBudget>(new FakeDailyBudget());
        Services.AddSingleton<IPasswordChange>(new FakePasswordChange());
        Services.AddSingleton<AccountDeletionFlow>();
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    private AccountDeletionFlow Flow => Services.GetRequiredService<AccountDeletionFlow>();

    private BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    [Fact]
    public void Settings_LeadToThePage()
    {
        var section = Render<Settings>().Find(".deletion-section");

        Assert.Equal("einstellungen/konto-loeschen", section.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void Warning_StandsBeforeThePassword()
    {
        var page = Render<AccountDeletion>();

        var warning = page.Find(".deletion-warning");
        Assert.All(FeedbackTexts.Deletion.Items, item => Assert.Contains(item, warning.TextContent));
        Assert.Contains(FeedbackTexts.Deletion.Consequences, warning.TextContent);
        Assert.Contains(FeedbackTexts.Deletion.NewAccount, warning.TextContent);
        Assert.True(page.Markup.IndexOf("deletion-warning", StringComparison.Ordinal) < page.Markup.IndexOf("deletion-password", StringComparison.Ordinal));
        var field = page.Find("#deletion-password");
        Assert.Equal(("password", "current-password"), (field.GetAttribute("type"), field.GetAttribute("autocomplete")));
        Assert.Equal(FeedbackTexts.Deletion.PasswordHint, page.Find("#" + field.GetAttribute("aria-describedby")).TextContent);
        Assert.Equal("einstellungen", page.Find(".deletion-cancel").GetAttribute("href"));
    }

    [Fact]
    public void EmptyPassword_IsNamed_AndNothingIsSent()
    {
        var page = Render<AccountDeletionView>();

        page.Find("form").Submit();

        Assert.Empty(deletion.Sent);
        Assert.Contains(FeedbackTexts.Deletion.PasswordMissing, page.Find("#deletion-password-error").TextContent);
    }

    [Fact]
    public async Task Deleted_EndsOnThePublicPage_AndNothingOfTheUserStays()
    {
        await state.GetAuthenticationStateAsync();
        drafts.Keep("text", "entwurf");
        watch.Report();
        var page = Render<AccountDeletionView>();

        Submit(page);
        deletion.Answer(AccountDeletionResult.Deleted);

        page.WaitForAssertion(() => Assert.EndsWith("/konto/loeschung", Navigation.Uri));
        Assert.True(Navigation.History.First().Options.ReplaceHistoryEntry);
        Assert.DoesNotContain(Password, Navigation.Uri);

        var done = Render<AccountDeletionDone>();

        Assert.Equal(FeedbackTexts.Deletion.DoneHeading, done.Find("h1").TextContent);
        Assert.Equal(FeedbackTexts.Deletion.Done, done.Find(".deletion-done").TextContent);
        Assert.False((await state.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);
        Assert.Null(drafts.Find<string>("text"));
        Assert.False(watch.Ended);
        Assert.Equal(1, profile.Forgotten);
    }

    [Fact]
    public async Task ReloadOrDirectCall_ClaimsNothing()
    {
        session.SignedIn = false;
        var signedOut = Render<CascadingAuthenticationState>(parameters => parameters.AddChildContent<AccountDeletionDone>());

        Assert.Equal(FeedbackTexts.Deletion.Heading, signedOut.Find("h1").TextContent);
        Assert.Null(Flow.TakeEnd());

        await Flow.StartAsyncWith(deletion, AccountDeletionResult.Deleted);
        Assert.Equal(AccountDeletionEnd.Deleted, Flow.TakeEnd());
        Assert.Null(Flow.TakeEnd());
    }

    [Fact]
    public async Task DirectCall_WhileSignedIn_SaysSo_AndKeepsTheLogin()
    {
        authorization.SetAuthorized("ben");

        var page = Render<AccountDeletionDone>();

        Assert.Equal(FeedbackTexts.Deletion.Heading, page.Find("h1").TextContent);
        Assert.Equal(FeedbackTexts.Deletion.StillSignedIn, page.Find(".deletion-signed-in").TextContent);
        Assert.True((await state.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);
        Assert.Equal(0, profile.Forgotten);
    }

    [Theory]
    [InlineData(AccountDeletionResult.TeamAccount, ".deletion-team", FeedbackTexts.Deletion.TeamAccount)]
    [InlineData(AccountDeletionResult.Locked, ".deletion-locked", FeedbackTexts.Deletion.Locked)]
    [InlineData(AccountDeletionResult.Refused, ".deletion-refused", FeedbackTexts.Deletion.Refused)]
    [InlineData(AccountDeletionResult.Unknown, ".deletion-unclear", FeedbackTexts.Deletion.Unclear)]
    [InlineData(AccountDeletionResult.PasswordInvalid, "#deletion-password-error", FeedbackTexts.Deletion.PasswordInvalid)]
    public void EachRefusal_HasItsOwnMessage(AccountDeletionResult result, string selector, string sentence)
    {
        var page = Render<AccountDeletionView>();

        Submit(page);
        deletion.Answer(result);

        page.WaitForAssertion(() => Assert.Contains(sentence, page.Find(selector).TextContent));
        Assert.Equal("", page.Find("#deletion-password").GetAttribute("value"));
        Assert.DoesNotContain("konto/loeschung", Navigation.Uri);
    }

    [Fact]
    public void IdentitysSentence_IsShown()
    {
        var page = Render<AccountDeletionView>();

        Submit(page);
        deletion.Answer(AccountDeletionResult.Locked, "Warte ein paar Minuten.");

        page.WaitForAssertion(() => Assert.Contains("Warte ein paar Minuten.", page.Find("[role=alert]").TextContent));
    }

    [Fact]
    public void SecondSubmit_WhileTheFirstRuns_SendsNothing()
    {
        var page = Render<AccountDeletionView>();

        Submit(page);
        Submit(page);

        Assert.Equal([Password], deletion.Sent);
        Assert.Equal(FeedbackTexts.Deletion.Deleting, page.Find("button").TextContent);
        Assert.Empty(page.FindAll(".deletion-cancel"));
    }

    // The 204 got lost and ended the login: neither "deleted" nor "expired" would be true for sure.
    [Fact]
    public async Task Unclear_ThenSignedOut_SaysThatItIsOpen()
    {
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.Unknown);
        watch.Report();

        await Flow.StartAsyncWith(deletion, AccountDeletionResult.SignedOut);
        var done = Render<AccountDeletionDone>();

        Assert.Equal(FeedbackTexts.Deletion.SignedOutHeading, done.Find("h1").TextContent);
        Assert.Equal(FeedbackTexts.Deletion.SignedOutUnclear, done.Find(".deletion-open").TextContent);
        Assert.False(watch.Ended);
    }

    [Fact]
    public async Task SignedOut_AtTheFirstTry_LeavesTheWordToTheShell()
    {
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.SignedOut);

        Assert.Null(Flow.Last);
        Assert.Null(Flow.TakeEnd());
        Assert.DoesNotContain("konto/loeschung", Navigation.Uri);
    }

    // The gateway's limit after a lost answer proves nothing, Identity's own refusal does.
    [Fact]
    public async Task Unclear_StaysUntilIdentityAnswers()
    {
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.Unknown);
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.Refused);
        Assert.Equal(AccountDeletionResult.Unknown, Flow.Last?.Result);

        await Flow.StartAsyncWith(deletion, AccountDeletionResult.PasswordInvalid);
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.Refused);

        Assert.Equal(AccountDeletionResult.Refused, Flow.Last?.Result);
    }

    // Leaving takes the message along only if nobody has read it yet.
    [Fact]
    public async Task LeftWhileItRuns_TheErrorWaitsForTheReturn()
    {
        var page = Render<AccountDeletionView>();
        Submit(page);
        await DisposeComponentsAsync();

        deletion.Answer(AccountDeletionResult.Refused);
        var back = Render<AccountDeletionView>();

        back.WaitForAssertion(() => Assert.Contains(FeedbackTexts.Deletion.Refused, back.Find("[role=alert]").TextContent));
        await DisposeComponentsAsync();
        Assert.Empty(Render<AccountDeletionView>().FindAll(".deletion-refused"));
    }

    [Fact]
    public async Task LeftWhileItRuns_TheDeletionStillEndsOnItsPage()
    {
        Submit(Render<AccountDeletionView>());
        await DisposeComponentsAsync();
        Navigation.NavigateTo("/themen");
        var settled = new TaskCompletionSource();
        Flow.Changed += settled.SetResult;

        deletion.Answer(AccountDeletionResult.Deleted);
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);

        Assert.EndsWith("/konto/loeschung", Navigation.Uri);
    }

    [Theory]
    [InlineData(AccountDeletionResult.Deleted)]
    [InlineData(AccountDeletionResult.Unknown)]
    public async Task AnotherAccount_NeverSeesTheResult(AccountDeletionResult result)
    {
        await Flow.StartAsyncWith(deletion, result);

        await SignInAsync("konto-b");

        Assert.Null(Flow.Last);
        Assert.Null(Flow.TakeEnd());

        // The open question is gone too, a 401 means the usual.
        await Flow.StartAsyncWith(deletion, AccountDeletionResult.SignedOut);
        Assert.Null(Flow.TakeEnd());
    }

    [Theory]
    [InlineData(AccountDeletionResult.Deleted)]
    [InlineData(AccountDeletionResult.Refused)]
    public async Task AnswerAfterAnotherLogin_IsDropped(AccountDeletionResult result)
    {
        var running = Flow.StartAsync(Password);
        await SignInAsync("konto-b");
        var here = Navigation.Uri;

        deletion.Answer(result);
        await running;

        Assert.Null(Flow.Last);
        Assert.Null(Flow.TakeEnd());
        Assert.False(Flow.Running);
        Assert.Equal(here, Navigation.Uri);
        Assert.True((await state.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);
    }

    [Theory]
    [InlineData(AccountDeletionResult.Deleted)]
    [InlineData(AccountDeletionResult.Unknown)]
    [InlineData(null)]
    public async Task Password_DoesNotStayInMemory(AccountDeletionResult? result)
    {
        var page = Render<AccountDeletionView>();
        var view = page.Instance;
        page.Find("#deletion-password").Input(Password);
        Assert.Contains(Password, Texts(view));

        if (result is { } answer)
        {
            page.Find("form").Submit();
            deletion.Answer(answer);
        }
        else
        {
            await DisposeComponentsAsync();
        }

        Assert.DoesNotContain(Password, Texts(view));
        Assert.DoesNotContain(Password, Texts(Flow));
    }

    private static List<string?> Texts(object holder) =>
        [.. holder.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(field => field.GetValue(holder) as string)];

    private static void Submit(IRenderedComponent<AccountDeletionView> page)
    {
        page.Find("#deletion-password").Input(Password);
        page.Find("form").Submit();
    }

    private async Task SignInAsync(string account)
    {
        session.Account = account;
        await state.Refresh();
    }
}

// Holds each call until the test answers it.
internal sealed class FakeAccountDeletion : IAccountDeletion
{
    private TaskCompletionSource<AccountDeletionOutcome> answer = new();

    public List<string> Sent { get; } = [];

    public Task<AccountDeletionOutcome> DeleteAsync(string currentPassword)
    {
        Sent.Add(currentPassword);
        answer = new TaskCompletionSource<AccountDeletionOutcome>();
        return answer.Task;
    }

    public void Answer(AccountDeletionResult result, string? message = null) =>
        answer.SetResult(new AccountDeletionOutcome(result, message));
}

internal static class AccountDeletionFlowSteps
{
    public static async Task StartAsyncWith(this AccountDeletionFlow flow, FakeAccountDeletion deletion, AccountDeletionResult result)
    {
        var running = flow.StartAsync("mein geheimes passwort");
        deletion.Answer(result);
        await running;
    }
}