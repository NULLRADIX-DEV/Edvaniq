using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #562: a topic outline works by keyboard alone and reads at every width.
public sealed class OutlinePageTests(WebShell shell)
{
    private static readonly string Path = $"/lernziele/{Material.GoalId}/themengeruest";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task EveryStep_ReadsAtEveryWidth(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerAsync(browser, []));
        await Assertions.Expect(page.Page.Locator(".outline-name")).ToHaveCountAsync(4);
        await CheckAsync(page.Page, $"the proposal at {width} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, Path);

        await page.Page.Locator(".outline-rename").First.ClickAsync();
        await CheckAsync(page.Page, $"renaming at {width} px");
        await page.Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Page.Locator(".outline-rename").First).ToBeFocusedAsync();

        await page.Page.Locator(".outline-change-input").ClickAsync();
        await Assertions.Expect(page.Page.Locator("#outline-subject")).ToBeVisibleAsync();
        await CheckAsync(page.Page, $"the form at {width} px");
        await page.Page.Locator(".outline-back").ClickAsync();

        await page.Page.Locator(".outline-confirm").ClickAsync();
        await Assertions.Expect(page.Page.Locator(".lessons-list li")).ToHaveCountAsync(2);
        await CheckAsync(page.Page, $"the lessons at {width} px");
    }

    [Fact]
    public async Task KeyboardAlone_ChangesAndTakesTheTopics()
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser => AnswerAsync(browser, sent));
        var keys = page.Page.Keyboard;

        // Removing leads to the undo, the undo back to the topic.
        await page.Page.Locator(".outline-remove").First.FocusAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".outline-undo")).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".outline-name").First).ToBeFocusedAsync();

        // A new one keeps the focus in the empty field, for the next.
        var name = page.Page.Locator("#outline-add-name");
        await name.FocusAsync();
        await keys.TypeAsync("Evolution");
        await keys.PressAsync("Enter");
        await Assertions.Expect(name).ToHaveValueAsync("");
        await Assertions.Expect(name).ToBeFocusedAsync();
        Assert.Empty(sent);

        await page.Page.Locator(".outline-confirm").FocusAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("h2[data-focus-rescue]")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".outline-status")).ToContainTextAsync("Deine Themen sind übernommen.");
        using var body = JsonDocument.Parse(Assert.Single(sent));
        Assert.Equal(
            ["Zellbiologie", "Genetik", "Evolution"],
            body.RootElement.GetProperty("topics").EnumerateArray().Select(topic => topic.GetProperty("name").GetString()));
    }

    // #564: from one topic over the question back to the learning texts, without a mouse
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task OneTopic_LeadsToItsTexts_ByKeyboard(int width)
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/lernziele/neu", width, prepare: browser => AnswerDirectAsync(browser, sent));
        await CheckAsync(page.Page, $"the start with one topic at {width} px");

        await page.Page.Locator("#quick-start-topic").FocusAsync();
        await page.Page.Keyboard.TypeAsync("Java");
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".outline-area")).ToHaveCountAsync(2);
        await CheckAsync(page.Page, $"the areas at {width} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, Path);

        await page.Page.Locator(".outline-area").First.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".lessons-list li")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Page.Locator("h2[data-focus-rescue]")).ToBeFocusedAsync();
        await CheckAsync(page.Page, $"the texts of the area at {width} px");
        Assert.Equal([null, "Java"], sent.Select(body => JsonDocument.Parse(body).RootElement.GetProperty("goal").GetString()));
    }

    // #564: the first text is there and today's plan has a block for it
    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task AReadyText_LeadsIntoTheSession(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerGoalAsync(browser, []);
            await browser.RouteAsync("**/api/content/outlines?learningGoalId=*", route => FulfillAsync(route, Outline(confirmed: true, first: "ready")));
            await browser.RouteAsync("**/api/planning/plan/today", route => FulfillAsync(route, new
            {
                studyDay = new DateOnly(2026, 12, 26),
                blocks = new[] { new { id = Material.BlockId, topicId = Material.TopicId, minutes = 20, kind = "learn", done = false, learningGoalId = Material.GoalId } },
                dailyGoal = "open",
                masteryAvailable = true,
                shortenedTopicIds = Array.Empty<Guid>(),
                notReadyTopicIds = Array.Empty<Guid>(),
            }));
        });

        var start = page.Page.Locator(".learn-now-button");
        await Assertions.Expect(start).ToHaveTextAsync("Jetzt lernen");
        await CheckAsync(page.Page, $"a ready text at {width} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, Path);
        await start.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"/lernen/{Material.BlockId}$"));
    }

    // The first request is unclear, the second one has its texts
    private static async Task AnswerDirectAsync(IPage page, List<string> sent)
    {
        await Material.AnswerGoalAsync(page, []);
        await page.RouteAsync("**/api/planning/learning-goals", route => FulfillAsync(route, Material.Goals[0]));
        await page.RouteAsync("**/api/content/outlines?learningGoalId=*", route => FulfillAsync(route, sent.Count > 1 ? Outline(confirmed: true) : Unclear));
        await page.RouteAsync("**/api/content/outlines", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            return FulfillAsync(route, sent.Count > 1 ? Outline(confirmed: true) : Unclear);
        });
    }

    private static object Unclear => new
    {
        id = Guid.Parse("4d5e6f7a-8b9c-4d0e-8f1a-2b3c4d5e6f7a"),
        learningGoalId = Material.GoalId,
        subject = "Java",
        weeks = 2,
        status = "unclear",
        direct = true,
        topics = Array.Empty<object>(),
        areas = new[] { "Java (Programmiersprache)", Material.LongWord },
    };

    // The goal, a proposal and its confirmation as Planning and Content answer them.
    internal static async Task AnswerAsync(IPage page, List<string> sent)
    {
        await Material.AnswerGoalAsync(page, []);
        await page.RouteAsync("**/api/content/outlines?learningGoalId=*", route => FulfillAsync(route, Outline(confirmed: sent.Count > 0)));
        await page.RouteAsync("**/api/content/outlines/*/confirmation", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            return FulfillAsync(route, Outline(confirmed: true));
        });
    }

    private static object Outline(bool confirmed, string first = "failed") => new
    {
        id = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e6f"),
        learningGoalId = Material.GoalId,
        subject = "Biologie",
        goal = (string?)null,
        weeks = 6,
        status = "ready",
        confirmedAt = confirmed ? new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc) : (DateTime?)null,
        topics = new object[]
        {
            new { name = "Zellbiologie", subtopics = new[] { "Zellkern", Material.LongWord }, lesson = confirmed ? Lesson(first, null) : null },
            new { name = "Genetik", subtopics = Array.Empty<string>(), lesson = confirmed ? Lesson("waiting", "quota") : null },
        },
    };

    private static object Lesson(string status, string? waitsFor) => new
    {
        documentId = Material.DocumentId,
        status,
        waitsFor,
        failureReason = status == "failed" ? "Die KI hat keinen brauchbaren Text geliefert." : null,
    };

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, state);
    }
}