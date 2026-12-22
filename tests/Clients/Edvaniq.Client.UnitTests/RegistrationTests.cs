using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// Registration page: hints, errors at the field, the same answer for every address.
public sealed class RegistrationTests : BunitContext
{
    private const string Password = "richtig-langes-passwort";

    private readonly FakeRegistration registration = new();

    private readonly FakeAccountConfirmations confirmations = new();

    public RegistrationTests()
    {
        Services.AddSingleton<IRegistration>(registration);
        Services.AddSingleton<IAccountConfirmations>(confirmations);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.AllowFocusRescue();
        JSInterop.SetupModule(LoginForm.FormValuesModule).Setup<string?[]?>("read", _ => true).SetResult(null);
    }

    [Fact]
    public void Fields_TellTheBrowserWhatTheyHold()
    {
        var page = Render<RegistrationView>();

        Assert.Equal("email", page.Find("#registration-email").GetAttribute("autocomplete"));
        Assert.Equal("new-password", page.Find("#registration-password").GetAttribute("autocomplete"));
        Assert.Equal("password", page.Find("#registration-password").GetAttribute("type"));
        Assert.Equal("nickname", page.Find("#registration-pseudonym").GetAttribute("autocomplete"));
        var year = page.Find("#registration-birth-year");
        Assert.Equal("numeric", year.GetAttribute("inputmode"));
        Assert.NotEqual("date", year.GetAttribute("type"));
        Assert.Equal("bday-year", year.GetAttribute("autocomplete"));
    }

    // Names a nickname, never a real name.
    [Fact]
    public void Pseudonym_SaysNoRealNameIsNeeded()
    {
        var page = Render<RegistrationView>();

        var hint = page.Find("#registration-pseudonym-hint");
        Assert.Equal(FeedbackTexts.Registration.PseudonymHint, hint.TextContent);
        Assert.Contains("registration-pseudonym-hint", page.Find("#registration-pseudonym").GetAttribute("aria-describedby"));
        Assert.Contains("Ein echter Name ist nicht nötig", hint.TextContent);
    }

    [Fact]
    public void Consent_LinksBothTexts()
    {
        var page = Render<RegistrationView>();

        var links = page.FindAll(".registration-consent a").Select(link => link.GetAttribute("href"));
        Assert.Equal(["nutzungsbedingungen", "datenschutz"], links);
    }

    [Fact]
    public void EmptyForm_MarksEachField_AndSendsNothing()
    {
        var page = Render<RegistrationView>();

        page.Find("form").Submit();

        Assert.Empty(registration.Registered);
        foreach (var id in new[] { "registration-email", "registration-password", "registration-invite", "registration-pseudonym", "registration-birth-year", "registration-consent" })
        {
            Assert.Equal("true", page.Find($"#{id}").GetAttribute("aria-invalid"));
        }

        Assert.Equal(FeedbackTexts.Registration.FixFields, page.Find("[role=alert] p").TextContent);
    }

    [Theory]
    [InlineData("zweitausendzehn")]
    [InlineData("20.10.2010")]
    public void BirthYear_MustBeANumber(string year)
    {
        var page = RenderFilled(year: year);

        page.Find("form").Submit();

        Assert.Empty(registration.Registered);
        Assert.EndsWith(FeedbackTexts.Registration.BirthYearMissing, page.Find("#registration-birth-year-error").TextContent.Trim());
    }

    [Fact]
    public void FilledForm_SendsTheAccount_WithTheVersionsShown()
    {
        var page = RenderFilled();

        page.Find("form").Submit();

        var (account, accepted) = Assert.Single(registration.Registered);
        Assert.Equal(new NewAccount("kim@example.org", Password, "EINLADUNG", "Kim", 2010), account);
        Assert.Equal(new LegalVersions("t1", "p1"), accepted);
    }

    // Everyone sees the same answer and the hint for minors, the age rule stays with Identity.
    [Fact]
    public void Accepted_ShowsTheMailHint_AndTheHintForMinors()
    {
        var page = RenderFilled();

        page.Find("form").Submit();

        var sent = page.Find(".registration-sent");
        Assert.Contains(FeedbackTexts.Registration.Sent, sent.TextContent);
        Assert.Contains("Bist du unter 18", sent.TextContent);
        Assert.Empty(page.FindAll("form.registration-form"));
    }

    [Fact]
    public void Accepted_ShowsTheHostsNote_AndTheDelay()
    {
        registration.Answers.Enqueue(CallOutcome<MailSent>.Ok(new MailSent(true, "Schau in dein Postfach.")));
        var page = RenderFilled();

        page.Find("form").Submit();

        var sent = page.Find(".registration-sent").TextContent;
        Assert.Contains("Schau in dein Postfach.", sent);
        Assert.Contains(FeedbackTexts.Login.MailDelayed, sent);
        Assert.DoesNotContain(FeedbackTexts.Registration.Sent, sent);
    }

    [Fact]
    public void Accepted_CanAskForANewLink_ForTheSameAddress()
    {
        confirmations.Resent.Clear();
        var page = RenderFilled();
        page.Find("form").Submit();

        page.Find(".registration-resend + p button").Click();

        Assert.Equal(["kim@example.org"], confirmations.Resent);
        Assert.Equal(FeedbackTexts.Login.Resent, page.Find(".registration-resend-note").TextContent);
    }

    [Fact]
    public void ARefusal_StandsAtItsField_AndTheRestStays()
    {
        registration.Answers.Enqueue(new CallOutcome<MailSent>(
            CallResult.Rejected, Messages: ["Dieser Einladungscode wurde schon benutzt."],
            FieldErrors: new Dictionary<string, string> { [RegistrationFields.InviteCode] = "Dieser Einladungscode wurde schon benutzt." }));
        var page = RenderFilled();

        page.Find("form").Submit();

        Assert.EndsWith("Dieser Einladungscode wurde schon benutzt.", page.Find("#registration-invite-error").TextContent.Trim());
        Assert.Equal("true", page.Find("#registration-invite").GetAttribute("aria-invalid"));
        Assert.Equal("kim@example.org", page.Find("#registration-email").GetAttribute("value"));
        Assert.Equal(Password, page.Find("#registration-password").GetAttribute("value"));
    }

    // New texts while the form was open: load them, ask for consent again, the rest stays.
    [Fact]
    public void OutdatedConsent_LoadsTheVersionsAgain_AndAsksAgain()
    {
        registration.Versions.Enqueue(CallOutcome<LegalVersions>.Ok(new LegalVersions("t1", "p1")));
        registration.Versions.Enqueue(CallOutcome<LegalVersions>.Ok(new LegalVersions("t2", "p2")));
        registration.Answers.Enqueue(new CallOutcome<MailSent>(
            CallResult.Rejected, Messages: ["Neu."], FieldErrors: new Dictionary<string, string> { [RegistrationFields.Consent] = "Neu." }));
        var page = RenderFilled();

        page.Find("form").Submit();

        Assert.Equal(2, registration.VersionCalls);
        Assert.False(page.Find("#registration-consent").HasAttribute("checked"));
        Assert.EndsWith("Neu.", page.Find("#registration-consent-error").TextContent.Trim());
        Assert.Equal(Password, page.Find("#registration-password").GetAttribute("value"));

        page.Find("#registration-consent").Change(true);
        page.Find("form").Submit();

        Assert.Equal(new LegalVersions("t2", "p2"), registration.Registered[^1].Accepted);
    }

    [Fact]
    public void Limited_ShowsTheHostsDetail_WithoutNumbers()
    {
        registration.Answers.Enqueue(new CallOutcome<MailSent>(CallResult.Limited, Messages: []));
        var page = RenderFilled();

        page.Find("form").Submit();

        var text = page.Find("[role=alert] p").TextContent;
        Assert.Equal(FeedbackTexts.Registration.Limited, text);
        Assert.DoesNotContain(text, char.IsDigit);
    }

    [Fact]
    public void Failed_ShowsTheRequestId()
    {
        registration.Answers.Enqueue(CallOutcome<MailSent>.Failed("4bf92f3577b34da6a3ce929d0e0e4736"));
        var page = RenderFilled();

        page.Find("form").Submit();

        Assert.Contains(FeedbackTexts.Registration.Failed, page.Find("[role=alert]").TextContent);
        Assert.Contains("4bf92f3577b34da6a3ce929d0e0e4736", page.Find("[role=alert]").TextContent);
    }

    [Fact]
    public void TextsUnavailable_SaysSo()
    {
        registration.Versions.Enqueue(CallOutcome<LegalVersions>.Failed());

        var page = Render<RegistrationView>();

        Assert.Equal(FeedbackTexts.Registration.TextsUnavailable, page.Find("[role=alert] p").TextContent);
    }

    private IRenderedComponent<RegistrationView> RenderFilled(string year = "2010")
    {
        var page = Render<RegistrationView>();
        page.Find("#registration-email").Input("kim@example.org");
        page.Find("#registration-password").Input(Password);
        page.Find("#registration-invite").Input("EINLADUNG");
        page.Find("#registration-pseudonym").Input("Kim");
        page.Find("#registration-birth-year").Input(year);
        page.Find("#registration-consent").Change(true);
        return page;
    }
}