using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// The mail link page: token from the fragment, never tells whether an account exists.
public sealed class AccountConfirmationTests : BunitContext
{
    private readonly JSRuntimeInvocationHandler<string?> taken;

    private FakeAccountConfirmations confirmations = new();

    public AccountConfirmationTests()
    {
        Services.AddSingleton<IAccountConfirmations>(_ => confirmations);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.AllowFocusRescue();
        taken = JSInterop.SetupModule(AccountConfirmationView.LinkTokenModule).Setup<string?>("take");
    }

    // Until the token has left the address bar the page shows no link and asks nothing.
    [Fact]
    public void BeforeTheTokenIsTaken_NoLinkAndNoCall()
    {
        var page = Render<AccountConfirmationView>();

        Assert.Empty(page.FindAll("a"));
        Assert.Empty(page.FindAll("form"));
        Assert.Empty(confirmations.Tokens);

        taken.SetResult("abc-123");
        page.WaitForAssertion(() => Assert.Equal(["abc-123"], confirmations.Tokens));
    }

    [Fact]
    public void TheToken_IsConfirmed_AndLeadsToTheLogin()
    {
        var confirmations = Use(new FakeAccountConfirmations());

        var page = Render<AccountConfirmationView>();

        page.WaitForAssertion(() => Assert.Equal(["abc-123"], confirmations.Tokens));
        var done = page.Find(".confirmation-done");
        Assert.Contains(FeedbackTexts.Confirmation.Confirmed, done.TextContent);
        Assert.Contains("Bist du unter 18", done.TextContent);
        Assert.Equal("login", page.Find("a[href=login]").GetAttribute("href"));
    }

    [Theory]
    [InlineData(ConfirmResult.Expired, FeedbackTexts.Confirmation.Expired)]
    [InlineData(ConfirmResult.Used, FeedbackTexts.Confirmation.Used)]
    [InlineData(ConfirmResult.Invalid, FeedbackTexts.Confirmation.Invalid)]
    public void ARefusedLink_HasItsText_AndOffersANewLink(ConfirmResult result, string text)
    {
        Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(result)));

        var page = Render<AccountConfirmationView>();

        page.WaitForAssertion(() => Assert.Equal(text, page.Find(".confirmation-refused p").TextContent));
        Assert.NotNull(page.Find("#confirmation-email"));
    }

    [Fact]
    public void ARefusedLink_ShowsTheHostsTitle()
    {
        Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(ConfirmResult.Expired, "Abgelaufen, hol dir einen neuen.")));

        var page = Render<AccountConfirmationView>();

        page.WaitForAssertion(() => Assert.Equal("Abgelaufen, hol dir einen neuen.", page.Find(".confirmation-refused p").TextContent));
    }

    [Fact]
    public void NoToken_IsAnInvalidLink_WithoutAsking()
    {
        var confirmations = Use(new FakeAccountConfirmations(), token: null);

        var page = Render<AccountConfirmationView>();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Confirmation.Invalid, page.Find(".confirmation-refused p").TextContent));
        Assert.Empty(confirmations.Tokens);
    }

    // The same fixed answer whether the address has an account or not.
    [Theory]
    [InlineData("kim@example.org")]
    [InlineData("niemand@example.org")]
    public void NewLink_AnswersTheSameForEveryAddress(string email)
    {
        var confirmations = Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(ConfirmResult.Expired)));
        var page = Render<AccountConfirmationView>();
        page.WaitForAssertion(() => page.Find("#confirmation-email"));

        page.Find("#confirmation-email").Input(email);
        page.Find(".confirmation-new-link form").Submit();

        Assert.Equal([email], confirmations.Resent);
        Assert.Equal(FeedbackTexts.Login.Resent, page.Find(".confirmation-resend-note").TextContent);
    }

    [Fact]
    public void NewLink_WithoutAddress_MarksTheField()
    {
        var confirmations = Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(ConfirmResult.Used)));
        var page = Render<AccountConfirmationView>();
        page.WaitForAssertion(() => page.Find("#confirmation-email"));

        page.Find(".confirmation-new-link form").Submit();

        Assert.Empty(confirmations.Resent);
        Assert.EndsWith(FeedbackTexts.Confirmation.EmailMissing, page.Find("#confirmation-email-error").TextContent.Trim());
    }

    [Fact]
    public void Unavailable_ShowsTheRequestId_AndCanTryAgain()
    {
        var confirmations = Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(ConfirmResult.Unavailable, TraceId: "4bf92f3577b34da6a3ce929d0e0e4736")));
        var page = Render<AccountConfirmationView>();
        page.WaitForAssertion(() => page.Find(".confirmation-failed"));

        Assert.Contains("4bf92f3577b34da6a3ce929d0e0e4736", page.Find(".confirmation-failed").TextContent);
        page.Find("button").Click();

        Assert.Equal(["abc-123", "abc-123"], confirmations.Tokens);
    }

    [Fact]
    public void Limited_NamesNoWait()
    {
        Use(new FakeAccountConfirmations(confirmed: new ConfirmOutcome(ConfirmResult.Limited)));

        var page = Render<AccountConfirmationView>();

        page.WaitForAssertion(() => Assert.Equal(FeedbackTexts.Confirmation.Limited, page.Find(".confirmation-limited p").TextContent));
    }

    private FakeAccountConfirmations Use(FakeAccountConfirmations confirmations, string? token = "abc-123")
    {
        taken.SetResult(token);
        this.confirmations = confirmations;
        return confirmations;
    }
}