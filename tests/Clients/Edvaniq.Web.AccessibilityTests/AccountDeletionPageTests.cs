using System.Net;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #536: the account is deleted on a phone with the keyboard alone, no real account is ever touched
public sealed class AccountDeletionPageTests(WebShell shell)
{
    private const string Settings = "/einstellungen";
    private const string Path = "/einstellungen/konto-loeschen";
    private const string Done = "/konto/loeschung";
    private const string Secret = "mein-geheimes-passwort";

    private const string WrongPassword = """{"status":400,"code":"current_password_invalid","title":"Dein Passwort stimmt nicht."}""";

    [Fact]
    public async Task KeyboardAlone_DeletesTheAccount_OnAPhone()
    {
        var answers = new Answers();
        await using var page = await OpenAsync(Settings, WebShell.PhoneWidth, answers);
        var browser = page.Page;
        var heading = browser.Locator("main h1");
        var password = browser.Locator("#deletion-password");
        var submit = browser.Locator(".deletion-form button[type=submit]");
        await ShellScanTests.WaitForContentAsync(browser, Settings);
        await AssertNameAsync(browser, shown: true);

        await TabToAsync(browser, browser.Locator(".deletion-link"));
        await browser.Keyboard.PressAsync("Enter");
        await Assertions.Expect(browser).ToHaveURLAsync(shell.Address + Path);
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await CheckAsync(browser, "the warning");

        await browser.Keyboard.PressAsync("Tab");
        await Assertions.Expect(password).ToBeFocusedAsync();
        await browser.Keyboard.PressAsync("Enter");
        await Assertions.Expect(browser.Locator("#deletion-password-error")).ToBeVisibleAsync();
        await Assertions.Expect(password).ToBeFocusedAsync();
        Assert.Empty(answers.Sent);
        await CheckAsync(browser, "a missing password");

        answers.Next = route => FulfillAsync(route, 400, WrongPassword);
        await browser.Keyboard.TypeAsync("falsch");
        await browser.Keyboard.PressAsync("Enter");
        await Assertions.Expect(browser.Locator("#deletion-password-error")).ToContainTextAsync("Dein Passwort stimmt nicht.");
        await Assertions.Expect(password).ToBeFocusedAsync();
        await Assertions.Expect(password).ToHaveValueAsync("");
        await CheckAsync(browser, "a wrong password");

        var held = new TaskCompletionSource();
        answers.Next = async route =>
        {
            await held.Task;
            await FulfillAsync(route, 503, """{"status":503}""");
        };
        await browser.Keyboard.TypeAsync(Secret);
        await browser.Keyboard.PressAsync("Tab");
        await Assertions.Expect(submit).ToBeFocusedAsync();
        await browser.Keyboard.PressAsync("Enter");
        await Assertions.Expect(submit).ToHaveTextAsync("Wird gelöscht …");
        await Assertions.Expect(submit).ToBeFocusedAsync();
        await Assertions.Expect(browser.Locator(".deletion-cancel")).ToHaveCountAsync(0);
        await browser.Keyboard.PressAsync("Enter");
        await CheckAsync(browser, "a running deletion");
        held.SetResult();
        await Assertions.Expect(browser.Locator("[role=alert] .deletion-unclear")).ToContainTextAsync("Vielleicht ist dein Konto schon gelöscht");
        await Assertions.Expect(submit).ToBeFocusedAsync();
        await Assertions.Expect(password).ToHaveValueAsync("");
        Assert.Equal(2, answers.Sent.Count);
        await CheckAsync(browser, "a lost answer");

        answers.Next = async route =>
        {
            await EndLoginAsync(browser);
            await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        };
        await browser.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(password).ToBeFocusedAsync();
        await browser.Keyboard.TypeAsync(Secret);
        await browser.Keyboard.PressAsync("Enter");

        await Assertions.Expect(browser).ToHaveURLAsync(shell.Address + Done);
        await Assertions.Expect(heading).ToHaveTextAsync("Dein Konto ist gelöscht");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(browser.Locator(".session-ended")).ToBeEmptyAsync();
        await AssertNameAsync(browser, shown: false);
        await CheckAsync(browser, "a deleted account");
        Assert.DoesNotContain(page.Requests, url => url.Contains(Secret, StringComparison.Ordinal));

        await browser.Keyboard.PressAsync("Tab");
        await Assertions.Expect(browser.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Zur Startseite" })).ToBeFocusedAsync();
    }

    [Fact]
    public async Task BackAndReload_ClaimNothing_AndShowNothingOfTheAccount()
    {
        var answers = new Answers();
        await using var page = await OpenAsync(Settings, WebShell.PhoneWidth, answers);
        var browser = page.Page;
        answers.Next = async route =>
        {
            await EndLoginAsync(browser);
            await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        };
        await browser.Locator(".deletion-link").PressAsync("Enter");
        await SubmitAsync(browser);
        await Assertions.Expect(browser.Locator(".deletion-done")).ToBeVisibleAsync();

        await browser.ReloadAsync();
        await page.WaitUntilInteractiveAsync();

        await Assertions.Expect(browser.Locator(".deletion-neutral")).ToBeVisibleAsync();
        await Assertions.Expect(browser.Locator("main h1")).ToHaveTextAsync("Konto löschen");
        await CheckAsync(browser, "a reload");

        await browser.GoBackAsync();

        await Assertions.Expect(browser).ToHaveURLAsync(shell.Address + "/login?returnUrl=" + Uri.EscapeDataString(Settings));
    }

    [Fact]
    public async Task LostAnswer_ThenSignedOut_SaysThatItIsOpen()
    {
        var answers = new Answers { Next = route => route.AbortAsync() };
        await using var page = await OpenAsync(Path, WebShell.PhoneWidth, answers);
        var browser = page.Page;
        await SubmitAsync(browser);
        await Assertions.Expect(browser.Locator(".deletion-unclear")).ToBeVisibleAsync();

        answers.Next = async route =>
        {
            await EndLoginAsync(browser);
            await FulfillAsync(route, 401, """{"status":401}""");
        };
        await SubmitAsync(browser);

        await Assertions.Expect(browser).ToHaveURLAsync(shell.Address + Done);
        await Assertions.Expect(browser.Locator("main h1")).ToHaveTextAsync("Du bist abgemeldet");
        await Assertions.Expect(browser.Locator("main h1")).ToBeFocusedAsync();
        await Assertions.Expect(browser.Locator(".deletion-open")).ToBeVisibleAsync();
        await Assertions.Expect(browser.Locator(".session-ended")).ToBeEmptyAsync();
        await CheckAsync(browser, "an open question");
    }

    [Fact]
    public async Task Cancel_LeadsBack_AndForgetsThePassword()
    {
        var answers = new Answers();
        await using var page = await OpenAsync(Path, WebShell.PhoneWidth, answers);
        var browser = page.Page;
        await browser.Locator("#deletion-password").FocusAsync();
        await browser.Keyboard.TypeAsync(Secret);
        await browser.Keyboard.PressAsync("Tab");
        await browser.Keyboard.PressAsync("Tab");
        await Assertions.Expect(browser.Locator(".deletion-cancel")).ToBeFocusedAsync();

        await browser.Keyboard.PressAsync("Enter");

        await Assertions.Expect(browser).ToHaveURLAsync(shell.Address + Settings);
        await Assertions.Expect(browser.Locator("main h1")).ToBeFocusedAsync();
        await browser.GoBackAsync();
        await Assertions.Expect(browser.Locator("#deletion-password")).ToHaveValueAsync("");
        Assert.Empty(answers.Sent);
    }

    // The narrowest phone with text at twice its size, then the system's own colors
    [Fact]
    public async Task EachState_FitsLargeText_AndForcedColors()
    {
        var answers = new Answers();
        await using var page = await OpenAsync(Path, 320, answers);
        var browser = page.Page;
        await browser.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });
        await browser.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        await CheckLargeAsync(browser, "the warning");

        (int Status, string Body, string Message)[] refusals =
        [
            (400, WrongPassword, "#deletion-password-error"),
            (403, """{"status":403,"code":"team_account"}""", ".deletion-team"),
            (429, """{"status":429,"code":"locked"}""", ".deletion-locked"),
            (429, """{"status":429}""", ".deletion-refused"),
            (503, """{"status":503,"traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}""", ".deletion-unclear"),
        ];
        foreach (var (status, body, message) in refusals)
        {
            answers.Next = route => FulfillAsync(route, status, body);
            await SubmitAsync(browser);
            await Assertions.Expect(browser.Locator(message)).ToBeVisibleAsync();
            await CheckLargeAsync(browser, message);
        }

        answers.Next = async route =>
        {
            await EndLoginAsync(browser);
            await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        };
        await SubmitAsync(browser);
        await Assertions.Expect(browser.Locator(".deletion-done")).ToBeVisibleAsync();
        await CheckLargeAsync(browser, "a deleted account");
    }

    private Task<ShellPage> OpenAsync(string path, int width, Answers answers) =>
        shell.OpenSignedInAsync(path, width, prepare: browser => browser.RouteAsync("**/api/identity/accounts/deletion", route =>
        {
            answers.Sent.Add(route.Request.PostData ?? "");
            return answers.Next(route);
        }));

    private static async Task SubmitAsync(IPage page)
    {
        await page.Locator("#deletion-password").FillAsync(Secret);
        await page.Locator("#deletion-password").PressAsync("Enter");
    }

    private static Task FulfillAsync(IRoute route, int status, string body) =>
        route.FulfillAsync(new RouteFulfillOptions { Status = status, ContentType = "application/problem+json", Body = body });

    // What the web host does after a real deletion, the stub account is shared by all tests
    private static async Task EndLoginAsync(IPage page)
    {
        var logout = await page.Context.APIRequest.DeleteAsync(new Uri(new Uri(page.Url), "/session").ToString());
        Assert.Equal((int)HttpStatusCode.NoContent, logout.Status);
    }

    private static Task AssertNameAsync(IPage page, bool shown) =>
        Assertions.Expect(page.Locator("#shell-nav .shell-nav-name")).ToHaveCountAsync(shown ? 1 : 0);

    private static async Task TabToAsync(IPage page, ILocator target)
    {
        for (var press = 0; press < 40; press++)
        {
            await page.Keyboard.PressAsync("Tab");
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }
        }

        Assert.Fail("The link did not get the focus within 40 presses of Tab");
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} at {state}");
    }

    private static Task CheckLargeAsync(IPage page, string state) => CheckAsync(page, $"{state} at 320 px with large text and forced colors");

    private sealed class Answers
    {
        public List<string> Sent { get; } = [];

        public Func<IRoute, Task> Next { get; set; } = route => route.AbortAsync();
    }
}