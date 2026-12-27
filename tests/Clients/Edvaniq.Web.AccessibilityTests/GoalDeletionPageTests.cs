using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #522: delete a goal by keyboard alone, on a narrow phone and on a desktop
public sealed class GoalDeletionPageTests(WebShell shell)
{
    private static readonly string Path = $"/lernziele/{Material.GoalId}/bearbeiten";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Delete_ByKeyboard_AsksAboutOwnCards_AndLeadsToTheGoalsLeft(int width)
    {
        var planning = new Planning();
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: planning.AnswerAsync);
        var keys = page.Page.Keyboard;
        var open = Button(page.Page, "Lernziel löschen");
        var heading = page.Page.Locator("#goal-delete-heading");

        await open.PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".goal-delete legend")).ToContainTextAsync("Zu diesem Lernziel gibt es 3 Karten von dir.");
        await CheckAsync(page.Page, $"the warning at {width} px");

        await Button(page.Page, "Abbrechen").PressAsync("Enter");
        await Assertions.Expect(open).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await keys.PressAsync("Escape");
        await Assertions.Expect(open).ToBeFocusedAsync();
        Assert.Empty(planning.Deleted);

        await keys.PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".goal-delete legend")).ToBeVisibleAsync();
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByLabel("Behalten", new PageGetByLabelOptions { Exact = true })).ToBeFocusedAsync();
        await keys.PressAsync("ArrowDown");
        await keys.PressAsync("Tab");
        await Assertions.Expect(Button(page.Page, "Endgültig löschen")).ToBeFocusedAsync();
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".goal-deleted")).ToContainTextAsync("Dein Lernziel ist gelöscht.");
        await Assertions.Expect(page.Page.Locator(".goal-card")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Page.Locator("h1")).ToBeFocusedAsync();
        await CheckAsync(page.Page, $"the goals left at {width} px");
        Assert.Equal(["?deleteOwnCards=true"], planning.Deleted);
    }

    [Fact]
    public async Task Failure_IsSaid_AndTheButtonKeepsTheFocus()
    {
        var planning = new Planning { Failing = true };
        await using var page = await shell.OpenSignedInAsync(Path, 320, prepare: planning.AnswerAsync);
        await Button(page.Page, "Lernziel löschen").PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".goal-delete legend")).ToBeVisibleAsync();
        await Button(page.Page, "Endgültig löschen").PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".goal-delete-problem")).ToContainTextAsync("ist noch da. Das Löschen hat nicht geklappt.");
        await Assertions.Expect(Button(page.Page, "Erneut versuchen")).ToBeFocusedAsync();
        await CheckAsync(page.Page, "a deletion that failed");

        planning.Failing = false;
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".goal-deleted")).ToBeVisibleAsync();
    }

    private static ILocator Button(IPage page, string name) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, state);
    }

    private sealed class Planning
    {
        public List<string> Deleted { get; } = [];

        public bool Failing { get; set; }

        public async Task AnswerAsync(IPage page)
        {
            await page.RouteAsync("**/api/planning/learning-goals", route => FulfillAsync(route, Deleted.Count > 0 ? Material.Goals[1..] : Material.Goals));
            await page.RouteAsync("**/api/planning/learning-goals/*", route =>
            {
                if (route.Request.Method != "DELETE")
                {
                    return FulfillAsync(route, Material.Goals[0]);
                }

                if (Failing)
                {
                    return route.FulfillAsync(new RouteFulfillOptions { Status = 500 });
                }

                Deleted.Add(new Uri(route.Request.Url).Query);
                return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
            });
            await page.RouteAsync("**/api/knowledge/topics*", route => FulfillAsync(route, Material.Topics));
            await page.RouteAsync("**/api/flashcards/cards/own-counts", route =>
                FulfillAsync(route, new { topics = new[] { new { topicId = Material.TopicId, ownCards = 3 } } }));
        }

        private static Task FulfillAsync(IRoute route, object body) =>
            route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
            });
    }
}