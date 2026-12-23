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

    private static object Outline(bool confirmed) => new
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
            new { name = "Zellbiologie", subtopics = new[] { "Zellkern", Material.LongWord }, lesson = confirmed ? Lesson("failed", null) : null },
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