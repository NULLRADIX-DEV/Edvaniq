using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #281 AC3: the overview of the goals reads on a phone, with goals and without: nothing scrolls sideways, also with a
// name that is one long word, every way on is big enough to hit, and axe-core finds nothing.
public sealed class GoalListPageTests(WebShell shell)
{
    private const string Path = "/lernziele";

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Goals_ReadAtEveryWidth(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser =>
            Material.AnswerGoalListAsync(browser, Material.Goals));
        var cards = page.Page.Locator(".goal-card");
        await Assertions.Expect(cards).ToHaveCountAsync(2);
        await Assertions.Expect(cards.Nth(0)).ToContainTextAsync("Klausur am 1. März 2027");
        await Assertions.Expect(cards.Nth(1)).ToContainTextAsync("Freies Lernen");

        // Material, topic directory (#294) and editing (#517).
        var links = cards.Nth(0).GetByRole(AriaRole.Link);
        await Assertions.Expect(links).ToHaveCountAsync(3);
        foreach (var link in await links.AllAsync())
        {
            await AssertLargeEnoughAsync(link);
        }

        await AssertLargeEnoughAsync(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Neues Lernziel" }));
        await CheckAsync(page.Page, $"{Path} with goals at {width} px");
    }

    // #515: the share comes from today's plan, a goal without one keeps its card
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Goals_ShowTheirShareOfTheDay(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerGoalListAsync(browser, Material.Goals);
            await browser.RouteAsync("**/api/planning/plan/today", route => route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new
                {
                    studyDay = new DateOnly(2027, 1, 20),
                    blocks = Array.Empty<object>(),
                    masteryAvailable = true,
                    learningGoals = new[]
                    {
                        new { id = Material.GoalId, name = "Biologie", examDate = (DateOnly?)new DateOnly(2027, 3, 1), daysToExam = (int?)40, minutesToday = 30 },
                        new { id = Material.OtherGoalId, name = "C# lernen", examDate = (DateOnly?)null, daysToExam = (int?)null, minutesToday = 0 },
                    },
                }, JsonSerializerOptions.Web),
            }));
        });

        await Assertions.Expect(page.Page.Locator(".goal-share")).ToHaveTextAsync(["Anteil an deiner Lernzeit heute: 30 Minuten", "Heute ist hier nichts eingeplant."]);
        await CheckAsync(page.Page, $"{Path} with shares at {width} px");
    }

    // #1070: the browser app only has the culture data of the browser's language, the date stays German anyway.
    [Fact]
    public async Task Date_IsGerman_InAJapaneseBrowser()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerGoalListAsync(browser, Material.Goals), locale: "ja-JP");
        await Assertions.Expect(page.Page.Locator(".goal-card .goal-exam").First).ToHaveTextAsync("Klausur am 1. März 2027");
        await CheckAsync(page.Page, $"{Path} in a Japanese browser");
    }

    [Fact]
    public async Task WithoutGoals_LeadsToTheAssistant()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerGoalListAsync(browser, []));
        var create = page.Page.Locator(".state-actions").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Lernziel anlegen" });
        await Assertions.Expect(create).ToBeVisibleAsync();
        await AssertLargeEnoughAsync(create);
        await CheckAsync(page.Page, $"{Path} without goals");

        await create.ClickAsync();

        await Assertions.Expect(page.Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/lernziele/neu$"));
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = (await target.BoundingBoxAsync())!;
        Assert.True(box.Height >= 44, $"The target is only {box.Height} px high.");
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways at {state}.");
        await AxeScan.AssertNoViolationsAsync(page, state);
    }
}