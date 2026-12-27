using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #1286: where to find help, next to material refused for violence or self-harm
public sealed class HelpOfferPageTests(WebShell shell)
{
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Offer_WorksByKeyboard_AndAsksNobodyElse(int width)
    {
        var without = await CallsAsync(width, offersHelp: false);
        await using var page = await OpenAsync(width, offersHelp: true);
        var offer = page.Page.GetByRole(AriaRole.Region, new PageGetByRoleOptions { Name = "Falls du mal reden möchtest" });
        await Assertions.Expect(offer).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("abgelehnt");

        var links = offer.GetByRole(AriaRole.Link);
        await Assertions.Expect(links).ToHaveCountAsync(4);
        await links.First.FocusAsync();
        await page.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(links.Nth(1)).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(links.Nth(2)).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(links.Nth(3)).ToBeFocusedAsync();

        var overflow = await page.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with the offer of help at {width} px");

        var host = new Uri(shell.Address).Authority;
        Assert.All(page.Requests.Select(url => new Uri(url)).Where(url => url.Scheme is "http" or "https"), url => Assert.Equal(host, url.Authority));
        Assert.Equal(without.Calls, Calls(page));
        Assert.Equal((without.Title, without.Path), (await page.Page.TitleAsync(), new Uri(page.Page.Url).PathAndQuery));
    }

    [Fact]
    public async Task OfferInTheList_HasNoViolations()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", 320, prepare: AnswerInTheListAsync);
        await Assertions.Expect(page.Page.Locator(".material-list .help-offer")).ToBeVisibleAsync();

        await AxeScan.AssertNoViolationsAsync(page.Page, "/themen with the offer of help in the list");
    }

    private async Task<(IReadOnlyList<string> Calls, string Title, string Path)> CallsAsync(int width, bool offersHelp)
    {
        await using var page = await OpenAsync(width, offersHelp);
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("abgelehnt");
        await Assertions.Expect(page.Page.Locator(".help-offer")).ToHaveCountAsync(0);
        return (Calls(page), await page.Page.TitleAsync(), new Uri(page.Page.Url).PathAndQuery);
    }

    private Task<ShellPage> OpenAsync(int width, bool offersHelp) =>
        shell.OpenSignedInAsync("/themen", width, prepare: browser => AnswerRefusedAsync(browser, offersHelp));

    internal static Task AnswerRefusedAsync(IPage page, bool offersHelp = true) =>
        Material.AnswerAsync(page, documents: [new[] { Refused(offersHelp) }], topics: [Array.Empty<object>()]);

    internal static Task AnswerInTheListAsync(IPage page)
    {
        object newest = new { id = Guid.NewGuid(), title = "Skript", status = "Ready", createdAt = DateTime.UtcNow, learningGoalId = Material.GoalId };
        return Material.AnswerAsync(page, documents: [new[] { newest, Refused(offersHelp: true) }], topics: [Array.Empty<object>()]);
    }

    // Each address once, a poll may come twice
    private static List<string> Calls(ShellPage page) =>
        [.. page.Requests.Select(url => new Uri(url).PathAndQuery).Where(path => path.StartsWith("/api/", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)];

    private static object Refused(bool offersHelp) => new
    {
        id = Material.DocumentId,
        title = "Aufsatz",
        status = "Failed",
        failureReason = "Ein Programm hat dieses Material abgelehnt.",
        createdAt = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc),
        learningGoalId = Material.GoalId,
        offersHelp,
    };
}