using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #379: the week at every width and by keyboard, an empty one leads to the next step
public sealed class WeekPlanPageTests(WebShell shell)
{
    private const string Path = "/plan";

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.TabletWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Week_ReadsAtEveryWidth(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser => Material.AnswerWeekAsync(browser, Material.Week()));
        var days = page.Page.Locator(".week-day");
        await Assertions.Expect(days).ToHaveCountAsync(3);
        await Assertions.Expect(days.Nth(0).Locator("h2")).ToHaveTextAsync("Heute, Mittwoch, 11. November");
        await Assertions.Expect(days.Nth(0).Locator(".week-block")).ToHaveCountAsync(2);
        await Assertions.Expect(days.Nth(0).Locator(".week-block").Nth(1)).ToContainTextAsync(Material.LongWord);
        await Assertions.Expect(days.Nth(0).Locator(".week-block").Nth(1)).ToContainTextAsync("gekürzt");
        await Assertions.Expect(days.Nth(0).Locator(".block-goal")).ToHaveTextAsync(
            ["Lernziel: C# lernen", $"Lernziel: Biologie-Klausur {Material.LongWord}"]);
        await Assertions.Expect(days.Nth(1)).ToContainTextAsync("Nichts geplant.");
        await Assertions.Expect(page.Page.Locator(".plan-shortened")).ToContainTextAsync(Material.LongWord);

        var later = days.Nth(2);
        await Assertions.Expect(later.Locator(".week-block").First).ToBeHiddenAsync();
        await later.GetByRole(AriaRole.Button).PressAsync("Enter");
        await Assertions.Expect(later.Locator(".week-block").First).ToBeVisibleAsync();

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with a plan at {width} px");
    }

    // #515: both causes at once, one of them for a goal with a very long name
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task OverbookedGoals_SayWhy_AndLeadOn(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: AnswerOverbookedAsync);
        var hints = page.Page.Locator("[role=status] > .plan-overbooked");
        await Assertions.Expect(hints).ToHaveCountAsync(2);
        await Assertions.Expect(hints.Nth(0).Locator("li")).ToHaveTextAsync(["Thema ohne Namen", "Thema ohne Namen", "Thema ohne Namen", "Weitere Themen: 3"]);
        await Assertions.Expect(hints.Nth(1).Locator("li")).ToHaveTextAsync(["Photosynthese"]);
        foreach (var link in await hints.GetByRole(AriaRole.Link).AllAsync())
        {
            var box = (await link.BoundingBoxAsync())!;
            Assert.True(box.Height >= 44, $"A way on is only {box.Height} px high.");
        }

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with overbooked goals at {width} px");

        await hints.Nth(0).GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Lernzeit anpassen", Exact = true }).PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/einstellungen");
    }

    internal static Task AnswerOverbookedAsync(IPage page) => Material.AnswerWeekAsync(page, Material.Week(goals:
    [
        Overbooked("Physik", "budget", [.. Enumerable.Range(0, 6).Select(_ => Guid.NewGuid())]),
        Overbooked($"Biologie {Material.LongWord}", "examTooClose", [Material.TopicId]),
    ]));

    private static object Overbooked(string name, string cause, Guid[] topicIds) => new
    {
        id = Guid.NewGuid(),
        name,
        examDate = new DateOnly(2026, 11, 20),
        daysToExam = 9,
        minutesToday = 20,
        overbooked = new { cause, topicIds },
    };

    // Five blocks today and all seven days, without scrolling
    [Theory]
    [InlineData(1920, 950)]
    [InlineData(WebShell.DesktopWidth, 720)]
    [InlineData(WebShell.PhoneWidth, 812)]
    public async Task Week_FitsOnOneScreen(int width, int height)
    {
        string[] names = ["Lineare Suche", "Binäre Suche", "Bubblesort", "Sortieren durch Einfügen", "Mergesort"];
        var goal = Guid.NewGuid();
        var topics = names.Select((name, i) => new { id = Guid.NewGuid(), name, position = i, learningGoalId = goal, documentId = Material.TopicId, subtopics = Array.Empty<object>() }).ToArray();
        var blocks = topics.Select(topic => new { topicId = topic.id, minutes = 15, kind = "learn", learningGoalId = goal, reason = new { kind = "continue" } }).ToArray();
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerWeekAsync(browser, new
            {
                learningGoals = new[] { new { id = goal, name = "Algorithmen" } },
                days = Enumerable.Range(0, 7).Select(day => new { studyDay = new DateOnly(2026, 12, 24).AddDays(day), blocks = day == 3 ? [] : blocks }),
                masteryAvailable = true,
                shortenedTopicIds = Array.Empty<Guid>(),
                questionPoolsAvailable = true,
                notReadyTopicIds = Array.Empty<Guid>(),
            });
            await browser.RouteAsync("**/api/knowledge/topics", route => route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(topics, System.Text.Json.JsonSerializerOptions.Web),
            }));
        });
        await Assertions.Expect(page.Page.Locator(".week-day")).ToHaveCountAsync(7);
        await Assertions.Expect(page.Page.Locator(".week-block:visible .week-topic")).ToHaveTextAsync(names);

        await StartPageTests.AssertOneScreenAsync(page.Page, height, Path);
    }

    // #1070: the browser app only has the culture data of the browser's language, the days stay German anyway.
    [Fact]
    public async Task Days_AreGerman_InAJapaneseBrowser()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerWeekAsync(browser, Material.Week()), locale: "ja-JP");
        await Assertions.Expect(page.Page.Locator(".week-day h2")).ToHaveTextAsync(
            ["Heute, Mittwoch, 11. November", "Donnerstag, 12. November", "Freitag, 13. November"]);

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} in a Japanese browser");
    }

    [Fact]
    public async Task EmptyWeek_LeadsToANewLearningGoal()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerWeekAsync(browser, Material.Week("noTopics"));
            await Material.AnswerGoalListAsync(browser, []);
        });
        var next = page.Page.Locator(".state-actions").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Lernziel anlegen", Exact = true });
        await Assertions.Expect(next).ToBeVisibleAsync();

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} without topics at {WebShell.PhoneWidth} px");

        await next.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/lernziele/neu$"));
    }

    [Fact]
    public async Task EmptyWeek_WithAGoal_LeadsToTheMaterial()
    {
        await using var page = await shell.OpenSignedInAsync(Path, 320, prepare: async browser =>
        {
            await Material.AnswerWeekAsync(browser, Material.Week("noTopics"));
            await Material.AnswerGoalListAsync(browser, Material.Goals);
        });
        var next = page.Page.Locator(".state-actions").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Text einfügen", Exact = true });
        await Assertions.Expect(next).ToBeVisibleAsync();

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} without material at 320 px");

        await next.PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/themen(\\?.*)?$"));
    }

    private static async Task AssertNoSidewaysScrollAsync(IPage page)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways.");
    }
}