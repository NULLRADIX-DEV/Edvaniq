using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #264: request a link for a forgotten password and set a new one from it.
public sealed class PasswordResetTests : BunitContext
{
    private const string Password = "richtig-langes-passwort";

    private readonly FakePasswordReset resets = new();

    private readonly JSRuntimeInvocationHandler<string?> taken;

    public PasswordResetTests()
    {
        Services.AddSingleton<IPasswordReset>(resets);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.AllowFocusRescue();
        taken = JSInterop.SetupModule(AccountConfirmationView.LinkTokenModule).Setup<string?>("take");
    }

    // The same fixed answer whether the address has an account or not.
    [Theory]
    [InlineData("kim@example.org")]
    [InlineData("niemand@example.org")]
    public void Request_AnswersTheSameForEveryAddress(string email)
    {
        var page = Render<PasswordForgottenView>();

        page.Find("#reset-email").Input(email);
        page.Find("form").Submit();

        Assert.Equal([email], resets.Addresses);
        Assert.Equal(FeedbackTexts.Reset.Requested, page.Find("[role=status] .reset-note").TextContent);
    }

    [Fact]
    public void Request_ShowsTheHostsNotice()
    {
        resets.Requested = new ResendOutcome(ResendResult.Sent, Note: "Wenn es ein Konto gibt, ist eine Mail unterwegs.");
        var page = Render<PasswordForgottenView>();

        page.Find("#reset-email").Input("kim@example.org");
        page.Find("form").Submit();

        Assert.Equal("Wenn es ein Konto gibt, ist eine Mail unterwegs.", page.Find(".reset-note").TextContent);
    }

    [Fact]
    public void Request_Limited_NamesNoWait()
    {
        resets.Requested = new ResendOutcome(ResendResult.Limited);
        var page = Render<PasswordForgottenView>();

        page.Find("#reset-email").Input("kim@example.org");
        page.Find("form").Submit();

        Assert.Equal(FeedbackTexts.Reset.RequestLimited, page.Find(".reset-note").TextContent);
        Assert.DoesNotContain(page.Find(".reset-note").TextContent, char.IsDigit);
    }

    [Fact]
    public void Request_WithoutAddress_MarksTheField()
    {
        var page = Render<PasswordForgottenView>();

        page.Find("form").Submit();

        Assert.Empty(resets.Addresses);
        Assert.Equal("true", page.Find("#reset-email").GetAttribute("aria-invalid"));
    }

    // Until the token has left the address bar the page shows no link and asks nothing.
    [Fact]
    public void BeforeTheTokenIsTaken_NoLinkAndNoCall()
    {
        var page = Render<PasswordNewView>();

        Assert.Empty(page.FindAll("a"));
        Assert.Empty(page.FindAll("form"));
        Assert.Empty(resets.Completed);

        taken.SetResult("abc");
        page.WaitForAssertion(() => page.Find("form"));
    }

    [Fact]
    public void TheRules_StandUnderTheField_BeforeSending()
    {
        var page = RenderNew();

        var hint = page.Find("#reset-new-hint");
        Assert.Equal(FeedbackTexts.Password.NewHint, hint.TextContent);
        Assert.Contains("reset-new-hint", page.Find("#reset-new").GetAttribute("aria-describedby"));
        Assert.Equal("new-password", page.Find("#reset-new").GetAttribute("autocomplete"));
        Assert.Equal("new-password", page.Find("#reset-repeat").GetAttribute("autocomplete"));
    }

    [Fact]
    public void AMismatch_StandsAtTheRepeat_WithoutACall()
    {
        var page = RenderNew();

        page.Find("#reset-new").Input(Password);
        page.Find("#reset-repeat").Input(Password + "x");
        page.Find("form").Submit();

        Assert.Empty(resets.Completed);
        Assert.Equal("true", page.Find("#reset-repeat").GetAttribute("aria-invalid"));
        Assert.EndsWith(FeedbackTexts.Reset.Mismatch, page.Find("#reset-repeat-error").TextContent.Trim());
    }

    // No automatic login: a hint and the way to the login page.
    [Fact]
    public void Done_LeadsToTheLogin_AndForgetsTheToken()
    {
        var page = RenderNew();

        Fill(page);
        page.Find("form").Submit();

        Assert.Equal([("abc", Password)], resets.Completed);
        Assert.Contains(FeedbackTexts.Reset.Done, page.Find(".reset-done").TextContent);
        Assert.Equal("login", page.Find("a").GetAttribute("href"));
        Assert.Empty(page.FindAll("form"));
    }

    [Fact]
    public void BrokenRules_StandAtTheField_AndTheInputStays()
    {
        resets.Answers.Enqueue(new ResetOutcome(ResetResult.PasswordRules, "Dein Passwort braucht mindestens 12 Zeichen."));
        var page = RenderNew();

        Fill(page);
        page.Find("form").Submit();

        Assert.EndsWith("Dein Passwort braucht mindestens 12 Zeichen.", page.Find("#reset-new-error").TextContent.Trim());
        Assert.Equal(Password, page.Find("#reset-new").GetAttribute("value"));
    }

    [Theory]
    [InlineData(ResetResult.Expired, FeedbackTexts.Reset.Expired)]
    [InlineData(ResetResult.Used, FeedbackTexts.Reset.Used)]
    [InlineData(ResetResult.Invalid, FeedbackTexts.Reset.Invalid)]
    public void ADeadLink_OffersANewOne_AndTheInputStays(ResetResult result, string text)
    {
        resets.Answers.Enqueue(new ResetOutcome(result));
        var page = RenderNew();

        Fill(page);
        page.Find("form").Submit();

        Assert.Contains(text, page.Find(".reset-refused").TextContent);
        Assert.Equal("konto/passwort-vergessen", page.Find(".reset-refused a").GetAttribute("href"));
        Assert.Equal(Password, page.Find("#reset-new").GetAttribute("value"));

        page.Find("form").Submit();

        Assert.Single(resets.Completed);
    }

    [Fact]
    public void NoToken_IsADeadLink_WithoutACall()
    {
        var page = RenderNew(token: null);

        Assert.Contains(FeedbackTexts.Reset.Invalid, page.Find(".reset-refused").TextContent);
        Fill(page);
        page.Find("form").Submit();

        Assert.Empty(resets.Completed);
    }

    [Fact]
    public void Limited_NamesNoWait()
    {
        resets.Answers.Enqueue(new ResetOutcome(ResetResult.Limited));
        var page = RenderNew();

        Fill(page);
        page.Find("form").Submit();

        Assert.Equal(FeedbackTexts.Reset.Limited, page.Find(".reset-refused p").TextContent);
    }

    [Fact]
    public void Unavailable_ShowsTheRequestId()
    {
        resets.Answers.Enqueue(new ResetOutcome(ResetResult.Unavailable, TraceId: "4bf92f3577b34da6a3ce929d0e0e4736"));
        var page = RenderNew();

        Fill(page);
        page.Find("form").Submit();

        Assert.Contains("4bf92f3577b34da6a3ce929d0e0e4736", page.Find(".reset-failed").TextContent);
    }

    private IRenderedComponent<PasswordNewView> RenderNew(string? token = "abc")
    {
        taken.SetResult(token);
        var page = Render<PasswordNewView>();
        page.WaitForAssertion(() => page.Find("form"));
        return page;
    }

    private static void Fill(IRenderedComponent<PasswordNewView> page)
    {
        page.Find("#reset-new").Input(Password);
        page.Find("#reset-repeat").Input(Password);
    }
}