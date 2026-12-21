using System.Text.Json;

using Edvaniq.Testing;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #264: forgotten password on a phone, by keyboard, clean for axe and the CSP, the token never left in the address.
public sealed class PasswordResetPageTests(WebShell shell)
{
    private const string Token = "geheimer-token-aus-der-mail";

    private const string Password = "richtig-langes-passwort";

    [Fact]
    public async Task FromTheLogin_ALinkIsRequested_ByKeyboard()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/login", WebShell.PhoneWidth);
        string? sent = null;
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/password-resets", async route =>
        {
            sent = route.Request.PostData;
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 202,
                ContentType = "application/json",
                Body = """{"mailDelayed":false,"notice":"Wenn es ein Konto mit dieser Adresse gibt, ist eine Mail unterwegs."}""",
            });
        });

        await TabToAsync(page.Page, "a[href='konto/passwort-vergessen']");
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/konto/passwort-vergessen");
        await TabToAsync(page.Page, "#reset-email");
        await page.Page.Keyboard.TypeAsync("kim@example.org");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("[role=status] .reset-note")).ToHaveTextAsync("Wenn es ein Konto mit dieser Adresse gibt, ist eine Mail unterwegs.");
        Assert.Equal("kim@example.org", JsonDocument.Parse(sent!).RootElement.GetProperty("email").GetString());
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/konto/passwort-vergessen at {WebShell.PhoneWidth} px");
    }

    // Public, and a signed-in user can use it as well.
    [Fact]
    public async Task SignedIn_ThePageStillWorks()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/login", WebShell.PhoneWidth);
        await page.Page.FillAsync("#login-name", StubService.UserName);
        await page.Page.FillAsync("#login-password", StubService.Password);
        await page.Page.ClickAsync("form button[type=submit]");
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/");
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/password-resets", route => route.FulfillAsync(
            new RouteFulfillOptions { Status = 202, ContentType = "application/json", Body = """{"mailDelayed":false}""" }));

        await page.Page.GotoAsync(shell.Address + "/konto/passwort-vergessen");
        await page.Page.FillAsync("#reset-email", "kim@example.org");
        await page.Page.ClickAsync(".reset-form button[type=submit]");

        await Assertions.Expect(page.Page.Locator(".reset-note")).ToContainTextAsync("Link unterwegs");
        Assert.Equal(shell.Address + "/konto/passwort-vergessen", page.Page.Url);
        Assert.Empty(page.PolicyViolations);
    }

    [Fact]
    public async Task NewPassword_ByKeyboard_LeavesNoTokenInTheAddress_AndDoesNotSignIn()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        string? sent = null;
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/password-resets/complete", async route =>
        {
            sent = route.Request.PostData;
            await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        });

        await page.Page.GotoAsync(shell.Address + "/konto/passwort-neu#t=" + Token);
        await Assertions.Expect(page.Page.Locator("#reset-new")).ToBeVisibleAsync();
        Assert.Equal(shell.Address + "/konto/passwort-neu", page.Page.Url);
        await Assertions.Expect(page.Page.Locator("#reset-new-hint")).ToBeVisibleAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/konto/passwort-neu at {WebShell.PhoneWidth} px");

        await TabToAsync(page.Page, "#reset-new");
        await page.Page.Keyboard.TypeAsync(Password);
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.TypeAsync(Password);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("[role=status] .reset-done")).ToBeVisibleAsync();
        using var body = JsonDocument.Parse(sent!);
        Assert.Equal(Token, body.RootElement.GetProperty("token").GetString());
        Assert.Equal(Password, body.RootElement.GetProperty("password").GetString());
        Assert.DoesNotContain(Token, page.Page.Url);
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Zur Anmeldung" })).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData("token_expired", "abgelaufen")]
    [InlineData("token_used", "schon benutzt")]
    [InlineData("token_invalid", "stimmt nicht")]
    public async Task ADeadLink_LeadsToANewOne(string code, string text)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/password-resets/complete", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 400,
            ContentType = "application/problem+json",
            Body = JsonSerializer.Serialize(new { status = 400, code }),
        }));

        await page.Page.GotoAsync(shell.Address + "/konto/passwort-neu#t=" + Token);
        await page.Page.FillAsync("#reset-new", Password);
        await page.Page.FillAsync("#reset-repeat", Password);
        await page.Page.ClickAsync(".reset-form button[type=submit]");

        await Assertions.Expect(page.Page.Locator("[role=alert] .reset-refused")).ToContainTextAsync(text);
        await Assertions.Expect(page.Page.Locator("#reset-new")).ToHaveValueAsync(Password);
        await page.Page.ClickAsync(".reset-refused a");
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/konto/passwort-vergessen");
        Assert.Empty(page.PolicyViolations);
    }

    [Fact]
    public async Task BrokenRules_StandAtTheField()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync(shell.Address + "/api/identity/accounts/password-resets/complete", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 400,
            ContentType = "application/problem+json",
            Body = """{"status":400,"code":"password_rules","title":"Dein Passwort braucht mindestens 12 Zeichen."}""",
        }));

        await page.Page.GotoAsync(shell.Address + "/konto/passwort-neu#t=" + Token);
        await page.Page.FillAsync("#reset-new", Password);
        await page.Page.FillAsync("#reset-repeat", Password);
        await page.Page.ClickAsync(".reset-form button[type=submit]");

        await Assertions.Expect(page.Page.Locator("#reset-new-error")).ToContainTextAsync("mindestens 12 Zeichen");
        await Assertions.Expect(page.Page.Locator("#reset-new")).ToBeFocusedAsync();
        Assert.Empty(page.PolicyViolations);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/konto/passwort-neu with broken rules at {WebShell.PhoneWidth} px");
    }

    // Presses Tab until the element has the focus, at most 40 times.
    private static async Task TabToAsync(IPage page, string selector)
    {
        for (var i = 0; i < 40; i++)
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