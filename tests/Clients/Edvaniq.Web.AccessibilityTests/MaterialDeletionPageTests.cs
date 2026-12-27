using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #533: delete material on a narrow phone, with the keyboard only
public sealed class MaterialDeletionPageTests(WebShell shell)
{
    private const int Narrow = 320;

    private static readonly Guid Other = Guid.Parse("4d5e6f7a-8b9c-4d0e-9f1a-2b3c4d5e6f7a");

    [Fact]
    public async Task Delete_ByKeyboard_LeadsTheFocusOn()
    {
        var content = new Content();
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: content.AnswerAsync);
        await Material.OpenListAsync(page.Page);
        var keys = page.Page.Keyboard;
        var first = DeleteButton(page.Page, "Skript Biologie");
        await first.FocusAsync();
        await keys.PressAsync("Enter");

        var heading = page.Page.Locator(".material-delete h3");
        await Assertions.Expect(heading).ToHaveTextAsync("„Skript Biologie“ löschen?");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await CheckAsync(page.Page, "the warning");

        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Endgültig löschen" })).ToBeFocusedAsync();
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Abbrechen" })).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(first).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await keys.PressAsync("Escape");
        await Assertions.Expect(first).ToBeFocusedAsync();
        Assert.Empty(content.Deleted);

        await keys.PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await keys.PressAsync("Tab");
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-deleted")).ToContainTextAsync("„Skript Biologie“ ist gelöscht.");
        await Assertions.Expect(page.Page.Locator("#material-list-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync(Material.LongWord);
        await Assertions.Expect(page.Page.Locator(".topic-list")).ToHaveCountAsync(0);
        await CheckAsync(page.Page, "one document less");

        await DeleteButton(page.Page, Material.LongWord).PressAsync("Enter");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await CheckAsync(page.Page, "the warning with a long title");
        await keys.PressAsync("Tab");
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-list")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Radio, new PageGetByRoleOptions { Name = "Text einfügen" })).ToBeFocusedAsync();
        await CheckAsync(page.Page, "nothing left");
        Assert.Equal([Material.DocumentId, Other], content.Deleted);
    }

    // #1220: the question about own cards, answered with the arrow keys
    [Fact]
    public async Task OwnCards_AreAskedFor_ByKeyboard()
    {
        var content = new Content { OwnCards = 3 };
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: content.AnswerAsync);
        await Material.OpenListAsync(page.Page);
        var keys = page.Page.Keyboard;
        await DeleteButton(page.Page, "Skript Biologie").PressAsync("Enter");

        var question = page.Page.GetByRole(AriaRole.Group, new PageGetByRoleOptions { Name = "Zu den Themen, die wegfallen, gibt es 3 Karten von dir." });
        await Assertions.Expect(question).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".material-delete h3")).ToBeFocusedAsync();
        await CheckAsync(page.Page, "the question about own cards");
        foreach (var choice in await question.Locator("label").AllAsync())
        {
            Assert.True((await choice.BoundingBoxAsync())!.Height >= 44, "A choice is too small.");
        }

        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByLabel("Behalten", new PageGetByLabelOptions { Exact = true })).ToBeFocusedAsync();
        await keys.PressAsync("ArrowDown");
        await Assertions.Expect(page.Page.GetByLabel("Mitlöschen", new PageGetByLabelOptions { Exact = true })).ToBeCheckedAsync();
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Endgültig löschen" })).ToBeFocusedAsync();
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-deleted")).ToContainTextAsync("„Skript Biologie“ ist gelöscht.");
        Assert.Equal(["?deleteOwnCards=true"], content.Choices);
    }

    [Fact]
    public async Task Failure_IsSaid_AndTheButtonKeepsTheFocus()
    {
        var content = new Content { Failing = true };
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: content.AnswerAsync);
        await Material.OpenListAsync(page.Page);
        await DeleteButton(page.Page, "Skript Biologie").PressAsync("Enter");
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Endgültig löschen" }).PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-delete-problem")).ToContainTextAsync("„Skript Biologie“ ist noch da.");
        var again = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Erneut versuchen" });
        await Assertions.Expect(again).ToBeFocusedAsync();
        await CheckAsync(page.Page, "a deletion that failed");

        content.Failing = false;
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-deleted")).ToContainTextAsync("„Skript Biologie“ ist gelöscht.");
        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync(Material.LongWord);
    }

    private static ILocator DeleteButton(IPage page, string title) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = $"Löschen: {title}", Exact = true });

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways with {state}.");
        foreach (var target in await page.Locator(".material-delete-open, .material-delete button").AllAsync())
        {
            Assert.True((await target.BoundingBoxAsync())!.Height >= 44, $"A target is too small with {state}.");
        }

        await AxeScan.AssertNoViolationsAsync(page, $"/themen with {state} at {Narrow} px");
    }

    // Two documents, the topics belong to the first. Knowledge drops them one answer later.
    private sealed class Content
    {
        private int topicCalls;

        public List<Guid> Deleted { get; } = [];

        public bool Failing { get; set; }

        public int OwnCards { get; init; }

        public List<string> Choices { get; } = [];

        public async Task AnswerAsync(IPage page)
        {
            await page.RouteAsync("**/api/content/documents", route => FulfillAsync(route, Left()));
            await page.RouteAsync("**/api/knowledge/documents/*/removed-topics", route => FulfillAsync(route, new[] { new { id = Material.TopicId } }));
            await page.RouteAsync("**/api/flashcards/cards/own-counts", route =>
                FulfillAsync(route, new { topics = new[] { new { topicId = Material.TopicId, ownCards = OwnCards } } }));
            await page.RouteAsync("**/api/content/documents/*", route =>
            {
                if (Failing)
                {
                    return route.FulfillAsync(new RouteFulfillOptions { Status = 500 });
                }

                Assert.Equal("DELETE", route.Request.Method);
                var address = new Uri(route.Request.Url);
                Deleted.Add(Guid.Parse(address.Segments[^1]));
                Choices.Add(address.Query);
                return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
            });
            await page.RouteAsync("**/api/knowledge/topics", route =>
                FulfillAsync(route, Deleted.Count > 0 && ++topicCalls > 1 ? Array.Empty<object>() : Material.Topics));
        }

        private object[] Left()
        {
            var other = new { id = Other, title = Material.LongWord, status = "Ready", createdAt = DateTime.UnixEpoch, learningGoalId = Material.GoalId };
            return [.. new[] { (Id: Material.DocumentId, Body: Material.Document("Ready")), (Id: Other, Body: other) }
                .Where(document => !Deleted.Contains(document.Id)).Select(document => document.Body)];
        }

        private static Task FulfillAsync(IRoute route, object body) =>
            route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(body, System.Text.Json.JsonSerializerOptions.Web),
            });
    }
}