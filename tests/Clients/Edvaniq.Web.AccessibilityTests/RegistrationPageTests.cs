using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #263: registration and the confirmation link on a phone, by keyboard, clean for axe and the CSP.
public sealed class RegistrationPageTests(WebShell shell)
{
    private const string Token = "geheimer-token-aus-der-mail";

    [Fact]
    public async Task Registration_ByKeyboard_ShowsTheSameAnswerForEveryone()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await AnswerVersionsAsync(page.Page);
        string? sent = null;
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts", async route =>
        {
            sent = route.Request.PostData;
            await route.FulfillAsync(new RouteFulfillOptions { Status = 202, ContentType = "application/json", Body = """{"mailDelayed":false}""" });
        });
        await page.Page.GotoAsync(shell.Address + "/registrieren");
        await Assertions.Expect(page.Page.Locator("#registration-email")).ToBeVisibleAsync();

        await TabToAsync(page.Page, "#registration-email");
        await page.Page.Keyboard.TypeAsync("kim@example.org");
        await TabToAsync(page.Page, "#registration-password");
        await page.Page.Keyboard.TypeAsync("richtig-langes-passwort");
        await TabToAsync(page.Page, "#registration-invite");
        await page.Page.Keyboard.TypeAsync("EINLADUNG");
        await TabToAsync(page.Page, "#registration-pseudonym");
        await page.Page.Keyboard.TypeAsync("Kim");
        await TabToAsync(page.Page, "#registration-birth-year");
        await page.Page.Keyboard.TypeAsync("2010");
        await TabToAsync(page.Page, "#registration-consent");
        await page.Page.Keyboard.PressAsync("Space");
        await TabToAsync(page.Page, ".registration-form button[type=submit]");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("[role=status] .registration-sent")).ToContainTextAsync("Bist du unter 18");
        using var body = JsonDocument.Parse(sent!);
        Assert.Equal("t1", body.RootElement.GetProperty("acceptedTermsVersion").GetString());
        Assert.Equal(2010, body.RootElement.GetProperty("birthYear").GetInt32());
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/registrieren after sending at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task ARefusal_StandsAtItsField()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await AnswerVersionsAsync(page.Page);
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 400,
            ContentType = "application/problem+json",
            Body = """{"status":400,"code":"invite_redeemed","title":"Dieser Einladungscode wurde schon benutzt."}""",
        }));
        await page.Page.GotoAsync(shell.Address + "/registrieren");
        await Assertions.Expect(page.Page.Locator("#registration-email")).ToBeVisibleAsync();

        await page.Page.FillAsync("#registration-email", "kim@example.org");
        await page.Page.FillAsync("#registration-password", "richtig-langes-passwort");
        await page.Page.FillAsync("#registration-invite", "EINLADUNG");
        await page.Page.FillAsync("#registration-pseudonym", "Kim");
        await page.Page.FillAsync("#registration-birth-year", "2010");
        await page.Page.CheckAsync("#registration-consent");
        await page.Page.ClickAsync(".registration-form button[type=submit]");

        await Assertions.Expect(page.Page.Locator("#registration-invite-error")).ToContainTextAsync("schon benutzt");
        await Assertions.Expect(page.Page.Locator("#registration-invite")).ToBeFocusedAsync();
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/registrieren with a refusal at {WebShell.PhoneWidth} px");
    }

    // The token leaves the address bar and is sent only in the body.
    [Fact]
    public async Task ConfirmationLink_LeavesNoTokenInTheAddress()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        string? sent = null;
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/confirmations", async route =>
        {
            sent = route.Request.PostData;
            await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        });

        await page.Page.GotoAsync(shell.Address + "/konto/bestaetigen#t=" + Token);

        await Assertions.Expect(page.Page.Locator(".confirmation-done")).ToContainTextAsync("Deine Adresse ist bestätigt.");
        Assert.DoesNotContain(Token, page.Page.Url);
        Assert.Equal(shell.Address + "/konto/bestaetigen", page.Page.Url);
        Assert.Equal(Token, JsonDocument.Parse(sent!).RootElement.GetProperty("token").GetString());
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/konto/bestaetigen at {WebShell.PhoneWidth} px");
    }

    [Theory]
    [InlineData("token_expired", "abgelaufen")]
    [InlineData("token_used", "schon benutzt")]
    [InlineData("token_invalid", "stimmt nicht")]
    public async Task ARefusedLink_OffersANewOne_ByKeyboard(string code, string text)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/confirmations", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 400,
            ContentType = "application/problem+json",
            Body = JsonSerializer.Serialize(new { status = 400, code }),
        }));
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/confirmations/resend", route => route.FulfillAsync(
            new RouteFulfillOptions { Status = 202, ContentType = "application/json", Body = """{"mailDelayed":false}""" }));

        await page.Page.GotoAsync(shell.Address + "/konto/bestaetigen#t=" + Token);

        await Assertions.Expect(page.Page.Locator(".confirmation-refused")).ToContainTextAsync(text);
        Assert.DoesNotContain(Token, page.Page.Url);
        await TabToAsync(page.Page, "#confirmation-email");
        await page.Page.Keyboard.TypeAsync("kim@example.org");
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".confirmation-resend-note")).ToContainTextAsync("neuer Link unterwegs");
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/konto/bestaetigen after {code} at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task Terms_AreAProvisionalPage()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/nutzungsbedingungen", WebShell.PhoneWidth);

        await Assertions.Expect(page.Page.Locator(".draft-note")).ToContainTextAsync("Vorläufige Fassung");
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/nutzungsbedingungen at {WebShell.PhoneWidth} px");
    }

    private Task AnswerVersionsAsync(IPage page) =>
        page.RouteAsync(shell.Address + "/api/identity/legal-versions", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 200,
            ContentType = "application/json",
            Body = """{"termsVersion":"t1","privacyVersion":"p1"}""",
        }));

    // Presses Tab until the element has the focus, at most 30 times.
    private static async Task TabToAsync(IPage page, string selector)
    {
        for (var i = 0; i < 30; i++)
        {
            if (await page.Locator(selector).EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail($"Tab never reached {selector}.");
    }
}