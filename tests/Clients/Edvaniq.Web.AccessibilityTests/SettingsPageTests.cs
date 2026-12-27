using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #512 AC4: the daily budget is set on a phone with the keyboard alone. The field is large enough for the thumb, an error
// takes the focus to it, nothing scrolls sideways, and axe-core finds nothing in any state.
public sealed class SettingsPageTests(WebShell shell)
{
    private const string Path = "/einstellungen";

    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    [Fact]
    public async Task KeyboardAlone_SetsTheBudget_OnAPhone()
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser => AnswerAsync(browser, sent));
        var field = page.Page.GetByRole(AriaRole.Spinbutton, new PageGetByRoleOptions { Name = "Lernzeit pro Tag (Minuten)" });
        await Assertions.Expect(field).ToHaveValueAsync("60");
        await CheckAsync(page.Page, "loaded");
        await AssertLargeEnoughAsync(field);
        await AssertLargeEnoughAsync(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Speichern" }));

        await field.FocusAsync();
        await page.Page.Keyboard.PressAsync("Control+A");
        await page.Page.Keyboard.TypeAsync("800");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("#budget-minutes-error")).ToContainTextAsync("zwischen 1 und 720 Minuten");
        await Assertions.Expect(field).ToBeFocusedAsync();
        Assert.Empty(sent);
        await CheckAsync(page.Page, "an error");

        await page.Page.Keyboard.PressAsync("Control+A");
        await page.Page.Keyboard.TypeAsync("45");
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("[role=status] .budget-saved")).ToContainTextAsync("45 Minuten");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Zum Plan für heute" })).ToBeVisibleAsync();
        await CheckAsync(page.Page, "saved");
        using var week = JsonDocument.Parse(Assert.Single(sent));
        Assert.Equal(7, week.RootElement.EnumerateObject().Count());
        Assert.All(week.RootElement.EnumerateObject(), day => Assert.Equal(45, day.Value.GetInt32()));
    }

    // The buttons go in steps of five and stop at the limits, the keyboard has the arrow keys instead.
    [Fact]
    public async Task Buttons_ChangeTheMinutes()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser => AnswerAsync(browser, []));
        var field = page.Page.GetByRole(AriaRole.Spinbutton, new PageGetByRoleOptions { Name = "Lernzeit pro Tag (Minuten)" });
        var (less, more) = (page.Page.Locator(".field-step-down"), page.Page.Locator(".field-step-up"));
        await AssertLargeEnoughAsync(less);
        await AssertLargeEnoughAsync(more);

        await field.FillAsync("32");
        await more.ClickAsync();
        await Assertions.Expect(field).ToHaveValueAsync("35");
        await less.ClickAsync();
        await less.ClickAsync();
        await Assertions.Expect(field).ToHaveValueAsync("25");

        await field.FillAsync("3");
        await less.ClickAsync();
        await Assertions.Expect(field).ToHaveValueAsync("1");
        await field.FillAsync("720");
        await more.ClickAsync();
        await Assertions.Expect(field).ToHaveValueAsync("720");
        await field.PressAsync("ArrowDown");
        await Assertions.Expect(field).ToHaveValueAsync("719");
        await CheckAsync(page.Page, "the buttons");
    }

    // #296: the password change by keyboard
    [Fact]
    public async Task KeyboardAlone_ChangesThePassword_OnAPhone()
    {
        string? changed = null;
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await AnswerAsync(browser, []);
            await browser.RouteAsync("**/api/identity/accounts/password", route =>
            {
                changed = route.Request.PostData;
                return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
            });
        });
        var current = page.Page.Locator("#password-current");
        var heading = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Passwort ändern", Expanded = false });
        await AssertLargeEnoughAsync(heading);
        await Assertions.Expect(current).ToBeHiddenAsync();
        await heading.PressAsync("Enter");
        await Assertions.Expect(current).ToBeVisibleAsync();

        await current.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("#password-current-error")).ToBeVisibleAsync();
        await Assertions.Expect(current).ToBeFocusedAsync();
        await CheckAsync(page.Page, "a missing password");

        await page.Page.Keyboard.TypeAsync("altes-langes-passwort");
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.TypeAsync("neues-langes-passwort");
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.TypeAsync("neues-langes-passwort");
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("[role=status] .password-changed")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".password-form button[type=submit]")).ToBeFocusedAsync();
        await CheckAsync(page.Page, "a changed password");
        Assert.Contains("neues-langes-passwort", changed);
    }

    // Planning as the page sees it: 60 minutes by default, a stored week comes back as sent.
    internal static Task AnswerAsync(IPage page, List<string> sent) =>
        page.RouteAsync("**/api/planning/daily-budget", route =>
        {
            var body = route.Request.Method == "PUT" ? route.Request.PostData ?? "{}" : null;
            if (body is not null)
            {
                sent.Add(body);
            }

            var minutes = body is null ? 60 : JsonDocument.Parse(body).RootElement.GetProperty("monday").GetInt32();
            return route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new
                {
                    monday = minutes,
                    tuesday = minutes,
                    wednesday = minutes,
                    thursday = minutes,
                    friday = minutes,
                    saturday = minutes,
                    sunday = minutes,
                    isDefault = body is null,
                }),
            });
        });

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget, $"The target is {box.Height} px high.");
        Assert.True(box.Width >= SmallestTarget, $"The target is {box.Width} px wide.");
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways at {state}.");
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} at {state}");
    }
}