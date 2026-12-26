using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #296: the focus keeps a place on the page, and an error leads to its field
public sealed class FocusTests(WebShell shell)
{
    public static TheoryData<string, string> Retries { get; } = new()
    {
        { "/lernziele", "**/api/planning/learning-goals" },
        { "/themen", "**/api/content/documents" },
        { "/themen/verzeichnis", "**/api/content/documents" },
        { "/karten", "**/api/flashcards/cards/counts" },
        { "/einstellungen", "**/api/planning/daily-budget" },
        { "/", "**/api/planning/plan/today" },
        { "/plan", "**/api/planning/plan/week" },
    };

    [Theory]
    [MemberData(nameof(Retries))]
    public async Task Retry_KeepsTheFocus_AndLeadsToTheContent(string path, string request)
    {
        var fails = true;
        TaskCompletionSource? held = null;
        await using var page = await shell.OpenSignedInAsync(path, WebShell.PhoneWidth, prepare: async browser =>
        {
            if (path == "/themen/verzeichnis")
            {
                await TopicDirectoryPageTests.AnswerAsync(browser);
            }

            if (path == "/karten")
            {
                await CardListPageTests.AnswerAsync(browser);
            }

            await browser.RouteAsync(request, async route =>
            {
                if (held is not null)
                {
                    await held.Task;
                }

                await (fails ? route.AbortAsync() : route.FallbackAsync());
            });
        });
        var retry = page.Page.Locator("main .state-actions button").First;
        await Assertions.Expect(retry).ToHaveTextAsync("Erneut versuchen");

        held = new TaskCompletionSource();
        await retry.PressAsync("Enter");
        await Assertions.Expect(retry).ToHaveTextAsync("Wird geladen …");
        await Assertions.Expect(retry).ToBeFocusedAsync();
        held.SetResult();
        await Assertions.Expect(retry).ToHaveTextAsync("Erneut versuchen");
        await Assertions.Expect(retry).ToBeFocusedAsync();

        fails = false;
        await retry.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
        await ShellScanTests.WaitForContentAsync(page.Page, path);
    }

    [Fact]
    public async Task SentRegistration_MovesTheFocusToTheHeading()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync("**/api/identity/legal-versions", route => AnswerAsync(route, 200, """{"termsVersion":"t1","privacyVersion":"p1"}"""));
        await page.Page.RouteAsync("**/api/identity/accounts", route => AnswerAsync(route, 202, """{"mailDelayed":false}"""));
        await page.Page.GotoAsync(shell.Address + "/registrieren");
        await page.Page.FillAsync("#registration-email", "kim@example.org");
        await page.Page.FillAsync("#registration-password", "richtig-langes-passwort");
        await page.Page.FillAsync("#registration-invite", "EINLADUNG");
        await page.Page.FillAsync("#registration-pseudonym", "Kim");
        await page.Page.FillAsync("#registration-birth-year", "2010");
        await page.Page.CheckAsync("#registration-consent");

        await page.Page.Locator(".registration-form button[type=submit]").PressAsync("Enter");

        await AssertAnnouncedOnceAsync(page.Page, ".registration-sent");
    }

    [Fact]
    public async Task NewPassword_MovesTheFocusToTheHeading()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync("**/api/identity/accounts/password-resets/complete", route => route.FulfillAsync(new RouteFulfillOptions { Status = 204 }));
        await page.Page.GotoAsync(shell.Address + "/konto/passwort-neu#t=token");
        await page.Page.FillAsync("#reset-new", "richtig-langes-passwort");
        await page.Page.FillAsync("#reset-repeat", "richtig-langes-passwort");

        await page.Page.Locator("#reset-repeat").PressAsync("Enter");

        await AssertAnnouncedOnceAsync(page.Page, ".reset-done");
    }

    [Fact]
    public async Task RetriedConfirmation_MovesTheFocusToTheHeading()
    {
        var calls = 0;
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.RouteAsync("**/api/identity/accounts/confirmations", route =>
            ++calls == 1 ? route.AbortAsync() : route.FulfillAsync(new RouteFulfillOptions { Status = 204 }));
        await page.Page.GotoAsync(shell.Address + "/konto/bestaetigen#t=token");
        await Assertions.Expect(page.Page.Locator(".confirmation-failed")).ToBeVisibleAsync();

        await page.Page.Locator("main .state-actions button").PressAsync("Enter");

        await AssertAnnouncedOnceAsync(page.Page, ".confirmation-done");
    }

    [Fact]
    public async Task EmptyLogin_LeadsToTheFirstEmptyField()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/login", WebShell.PhoneWidth);
        var submit = page.Page.Locator("form button[type=submit]");

        await submit.PressAsync("Enter");
        await AssertMarkedAsync(page.Page, "#login-name", "login-missing");
        await Assertions.Expect(page.Page.Locator("#login-password")).ToHaveAttributeAsync("aria-invalid", "true");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/login with empty fields at {WebShell.PhoneWidth} px");

        await page.Page.FillAsync("#login-name", "kim");
        await submit.PressAsync("Enter");
        await AssertMarkedAsync(page.Page, "#login-password", "login-missing");
    }

    [Fact]
    public async Task MissingMaterial_LeadsToTheFieldThatNeedsIt()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]));
        var paste = page.Page.Locator("#paste-send");
        var upload = page.Page.Locator("#upload-send");
        await Material.OpenFormAsync(page.Page);

        await paste.PressAsync("Enter");
        await AssertMarkedAsync(page.Page, "#material-confirm", "material-confirm-message");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen without a confirmation at {WebShell.PhoneWidth} px");

        await Material.ConfirmAsync(page.Page);
        await paste.PressAsync("Enter");
        await AssertMarkedAsync(page.Page, "#paste-text", "paste-text-error");

        await page.Page.GetByLabel("Datei hochladen", new PageGetByLabelOptions { Exact = true }).And(page.Page.GetByRole(AriaRole.Radio)).CheckAsync();
        await upload.PressAsync("Enter");
        await AssertMarkedAsync(page.Page, "#upload-file", "upload-error");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with missing material at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task RetriedAnalysis_KeepsAPlaceOnThePage()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Failed", "Kaputt.") }, new[] { Material.Document("Analyzing") }], topics: [Material.Topics]);
            await Material.AnswerRetryAsync(browser, Material.Document("Uploaded"), []);
        });

        await page.Page.Locator("main .state-actions button").First.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task ReloadedDirectory_KeepsAPlaceOnThePage()
    {
        await using var page = await shell.OpenSignedInAsync("/themen/verzeichnis", WebShell.PhoneWidth, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await browser.RouteAsync("**/api/knowledge/topics/*/hidden", route => AnswerAsync(route, 404, """{"status":404}"""));
        });
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Photosynthese", Exact = true }).PressAsync("Enter");
        await page.Page.Locator(".topic-hide").First.PressAsync("Enter");

        await page.Page.Locator(".directory-edit-actions button").First.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
    }

    // The live region reads the message, a focus inside would read it twice.
    private static async Task AssertAnnouncedOnceAsync(IPage page, string message)
    {
        await Assertions.Expect(page.Locator($"[role=status] {message}")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("main h1")).ToBeFocusedAsync();
        Assert.Equal(0, await page.Locator($"[role=status] h1, {message} :focus").CountAsync());
    }

    // A live region would read the field's message a second time.
    private static async Task AssertMarkedAsync(IPage page, string field, string message)
    {
        await Assertions.Expect(page.Locator(field)).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(field)).ToHaveAttributeAsync("aria-invalid", "true");
        var describedBy = await page.Locator(field).GetAttributeAsync("aria-describedby");
        Assert.Contains(message, describedBy!.Split(' '));
        await Assertions.Expect(page.Locator("#" + message)).Not.ToBeEmptyAsync();
        Assert.Equal(0, await page.Locator($"[role=alert] #{message}, [role=status] #{message}, #{message}[role]").CountAsync());
    }

    private static Task AnswerAsync(IRoute route, int status, string body) =>
        route.FulfillAsync(new RouteFulfillOptions { Status = status, ContentType = status < 400 ? "application/json" : "application/problem+json", Body = body });
}