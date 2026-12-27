using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// axe-core scans every page of the shell on a phone and on a desktop, with the menu open, signed in and with the
// backend gone. A single violation fails the test and the message names rule, impact, element and the page that
// explains the fix.
public sealed class ShellScanTests(WebShell shell)
{
    private const string NotFound = "/there-is-no-such-page";

    public static TheoryData<string, int> Pages { get; } = Combine(["/", "/login", "/registrieren", "/konto/bestaetigen", "/konto/passwort-vergessen", "/konto/passwort-neu", "/konto/loeschung", "/nutzungsbedingungen", "/datenschutz", "/ki-kennzeichnung", "/open-source", "/bausteine", NotFound]);

    public static TheoryData<string, int> SignedInPages { get; } = Combine(["/", "/plan", "/lernziele", "/lernziele/neu", "/systemstatus", "/themen", "/themen/verzeichnis", "/einstellungen", "/einstellungen/konto-loeschen"]);

    public static TheoryData<string, int> Login { get; } = Combine(["/login"]);

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_HasNoViolations(string path, int width)
    {
        await using var page = await shell.OpenAsync(shell.Address, path, width);

        await AxeScan.AssertNoViolationsAsync(page.Page, $"{path} at {width} px");
    }

    [Theory]
    [MemberData(nameof(SignedInPages))]
    public async Task SignedInPage_HasNoViolations(string path, int width)
    {
        await using var page = await shell.OpenSignedInAsync(path, width);
        await WaitForContentAsync(page.Page, path);

        await AxeScan.AssertNoViolationsAsync(page.Page, $"{path} signed in at {width} px");
    }

    // #569: Full HD at 200 % zoom, the drawing stood in front of the last links
    [Theory]
    [InlineData(960, 540)]
    [InlineData(853, 480)]
    public async Task FooterLinks_AreInFrontOfTheDrawing(int width, int height)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/login", width);
        await page.Page.SetViewportSizeAsync(width, height);
        await Assertions.Expect(page.Page.Locator(".thread-shown")).ToBeVisibleAsync();

        foreach (var link in await page.Page.Locator(".shell-footer a").AllAsync())
        {
            await link.ScrollIntoViewIfNeededAsync();
            var hit = await link.EvaluateAsync<bool>("""
                link => {
                    const box = link.getBoundingClientRect();
                    return link.contains(document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2));
                }
                """);
            Assert.True(hit, $"Something covers {await link.InnerTextAsync()} at {width}x{height}.");
        }
    }

    [Fact]
    public async Task OpenMenu_HasNoViolations()
    {
        await using var page = await shell.OpenSignedInAsync("/", WebShell.PhoneWidth);

        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Mehr", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Page.Locator("#shell-more")).ToBeVisibleAsync();

        await AxeScan.AssertNoViolationsAsync(page.Page, $"/ at {WebShell.PhoneWidth} px with the menu open");
    }

    // #255: longest pseudonym in the open menu on the narrowest phone, page stays as wide
    [Theory]
    [InlineData("Lernfuchs aus Lauingen 7")]
    [InlineData("LernfuchsWWWWWWWWWWWWWWW")]
    public async Task LongNameInTheOpenMenu_HasNoViolations_At320Pixels(string name)
    {
        await using var page = await shell.OpenSignedInAsync("/", 320, prepare: browser => browser.RouteAsync(
            "**/api/identity/accounts/me",
            route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = $$"""{"name":"{{name}}"}""" })));

        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Mehr", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Page.Locator("#shell-nav .shell-nav-name")).ToHaveTextAsync($"Angemeldet als {name}");
        Assert.True(await page.Page.Locator("#shell-nav .shell-nav-name").EvaluateAsync<bool>("name => name.scrollWidth <= name.clientWidth"), "The name is cut off.");

        var overflow = await page.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page is {overflow} px wider than the screen.");
        await AxeScan.AssertNoViolationsAsync(page.Page, "/ signed in at 320 px with the menu open and a long name");
    }

    // The warning when the server does not answer and a failed login are in the red pen colors. The login fails only
    // after the web host has given up on Identity, which takes a few seconds.
    [Theory]
    [MemberData(nameof(Login))]
    public async Task LoginWithoutBackend_HasNoViolations(string path, int width)
    {
        await using var page = await shell.OpenAsync(shell.AddressWithoutGateway, path, width);
        await Assertions.Expect(page.Page.Locator(".backend-banner")).ToBeVisibleAsync();

        await page.Page.GetByLabel("E-Mail oder Name").FillAsync("ben");
        await page.Page.GetByLabel("Passwort").FillAsync("richtig-langes-passwort");
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Anmelden" }).ClickAsync();
        await Assertions.Expect(page.Page.Locator(".login-hint")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 45_000 });

        await AxeScan.AssertNoViolationsAsync(page.Page, $"{path} with a failed login without a backend at {width} px");
    }

    // The status page shows the ping only once it has come back, the topics page its topics.
    internal static async Task WaitForContentAsync(IPage page, string path)
    {
        if (path == "/systemstatus")
        {
            await Assertions.Expect(page.Locator(".ping-result")).ToContainTextAsync("Alles in Ordnung");
        }

        if (path == "/")
        {
            await Assertions.Expect(page.Locator(".plan-blocks")).ToContainTextAsync("Photosynthese");
        }

        if (path == "/plan")
        {
            await Assertions.Expect(page.Locator(".week-days")).ToContainTextAsync("Photosynthese");
        }

        if (path == "/lernziele")
        {
            await Assertions.Expect(page.Locator(".goal-card")).ToHaveCountAsync(2);
        }

        if (path == "/karten/neu")
        {
            await Assertions.Expect(page.Locator("main form")).ToBeVisibleAsync();
        }

        if (path == "/lernziele/neu")
        {
            await Assertions.Expect(page.Locator(".quick-start form")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator(".goal-form")).ToBeVisibleAsync();
        }

        if (path == "/karten")
        {
            await Assertions.Expect(page.Locator("main .loading")).ToHaveCountAsync(0);
        }

        if (path == "/einstellungen")
        {
            await Assertions.Expect(page.Locator("#budget-minutes")).ToHaveValueAsync("60");
        }

        if (path == "/einstellungen/konto-loeschen")
        {
            await Assertions.Expect(page.Locator("#deletion-password")).ToBeVisibleAsync();
        }

        if (path == "/themen/verzeichnis")
        {
            await Assertions.Expect(page.Locator(".directory-list").First).ToContainTextAsync("Photosynthese");
        }

        if (path == "/themen")
        {
            await Assertions.Expect(page.Locator(".topic-list")).ToContainTextAsync("Photosynthese");
        }
    }

    private static TheoryData<string, int> Combine(string[] paths)
    {
        var data = new TheoryData<string, int>();
        foreach (var path in paths)
        {
            data.Add(path, WebShell.PhoneWidth);
            data.Add(path, WebShell.DesktopWidth);
        }

        return data;
    }
}