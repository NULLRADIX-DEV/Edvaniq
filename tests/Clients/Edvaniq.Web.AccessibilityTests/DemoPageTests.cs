using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #557: the demo learning goal by keyboard alone, on a narrow phone and on a desktop
public sealed class DemoPageTests(WebShell shell)
{
    private const string Name = "Demo: Suchen und Sortieren";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task OneKey_MakesTheDemo_AndItsPageSaysWhatItIs(int width)
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/lernziele/neu", width, prepare: browser => AnswerAsync(browser, sent));
        var open = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Demo-Lernziel anlegen", Exact = true });
        await Assertions.Expect(open).ToHaveAccessibleDescriptionAsync("Material: Edvaniq-Team, Lizenz CC0 1.0 (gemeinfrei).");
        await CheckAsync(page.Page, $"the start with the demo at {width} px");

        await open.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex($"/lernziele/{Material.GoalId}/start$"));
        var note = page.Page.Locator(".material-demo");
        await Assertions.Expect(note).ToContainTextAsync("Das ist ein Demo-Lernziel.");
        await Assertions.Expect(note.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", $"lernziele/{Material.GoalId}/bearbeiten");
        await CheckAsync(page.Page, $"the start of the demo at {width} px");
        using var body = JsonDocument.Parse(Assert.Single(sent));
        Assert.Equal(Material.GoalId, body.RootElement.GetProperty("learningGoalId").GetGuid());
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, state);
    }

    private static async Task AnswerAsync(IPage page, List<string> sent)
    {
        var goal = new
        {
            id = Material.GoalId,
            kind = "FreeLearning",
            name = Name,
            examType = (string?)null,
            examDate = (string?)null,
            level = (string?)null,
            outputLanguage = "de",
            goal = (string?)null,
            createdAt = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc),
            inPlan = true,
        };
        var document = new
        {
            id = Material.DocumentId,
            title = "Suchen in Listen",
            status = "Analyzing",
            createdAt = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc),
            origin = "demo",
            learningGoalId = Material.GoalId,
        };
        await Material.AnswerAsync(page, [new[] { document }], [Array.Empty<object>()]);
        await page.RouteAsync("**/api/planning/learning-goals", route =>
            FulfillAsync(route, route.Request.Method == "POST" ? goal : new[] { goal }));
        await page.RouteAsync($"**/api/planning/learning-goals/{Material.GoalId}", route => FulfillAsync(route, goal));
        await page.RouteAsync("**/api/content/demo", route =>
        {
            if (route.Request.Method != "POST")
            {
                return route.FulfillAsync(new RouteFulfillOptions { Status = 404 });
            }

            sent.Add(route.Request.PostData ?? "");
            return FulfillAsync(route, new { learningGoalId = Material.GoalId, documents = new[] { document } });
        });
    }

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });
}