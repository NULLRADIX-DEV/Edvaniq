using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #532: the material of one goal on a narrow phone, with the keyboard only
public sealed class GoalMaterialPageTests(WebShell shell)
{
    private const int Narrow = 320;

    [Fact]
    public async Task ChooseAGoal_AndPasteIntoIt_ByKeyboard()
    {
        var posted = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: browser => AnswerAsync(browser, posted));
        var keys = page.Page.Keyboard;
        var goal = page.Page.GetByLabel("Lernziel");
        await Assertions.Expect(goal).ToHaveValueAsync(Material.GoalId.ToString());
        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync("Skript Biologie");
        await CheckAsync(page.Page, "/themen with the first goal");

        await ChooseNextAsync(goal);

        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/themen?lernziel={Material.OtherGoalId}");
        await Assertions.Expect(goal).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Zu diesem Lernziel gibt es noch kein Material.");
        await CheckAsync(page.Page, "/themen with a goal without material");

        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Text einfügen" })).ToBeFocusedAsync();
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Datei hochladen" })).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("#upload-file")).ToBeFocusedAsync();
        await page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Text einfügen" }).PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("#paste-text")).ToBeFocusedAsync();
        await keys.TypeAsync("Eine Schleife wiederholt Anweisungen.");
        await Material.Confirmation(page.Page).FocusAsync();
        await keys.PressAsync("Space");
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync("Schleifen");
        using var sent = JsonDocument.Parse(Assert.Single(posted));
        Assert.Equal(Material.OtherGoalId, sent.RootElement.GetProperty("learningGoalId").GetGuid());
        await CheckAsync(page.Page, "/themen with the new text");
    }

    // The address carries the goal, so it stays over a reload and the way back leads to the one before.
    [Fact]
    public async Task Goal_StaysOverAReload_AndBackLeadsToTheOneBefore()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: browser => AnswerAsync(browser, []));
        var goal = page.Page.GetByLabel("Lernziel");
        await goal.SelectOptionAsync(Material.OtherGoalId.ToString());
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("noch kein Material");

        await page.Page.ReloadAsync();

        await Assertions.Expect(goal).ToHaveValueAsync(Material.OtherGoalId.ToString());
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("noch kein Material");

        await page.Page.GoBackAsync();

        await Assertions.Expect(goal).ToHaveValueAsync(Material.GoalId.ToString());
        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync("Skript Biologie");
    }

    [Fact]
    public async Task UnknownGoal_ShowsTheFirst_AndTheAddressSaysSo()
    {
        await using var page = await shell.OpenSignedInAsync($"/themen?lernziel={Guid.NewGuid()}", Narrow, prepare: browser => AnswerAsync(browser, []));

        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/themen?lernziel={Material.GoalId}");
        await Assertions.Expect(page.Page.Locator(".material-item-title")).ToHaveTextAsync("Skript Biologie");
    }

    [Fact]
    public async Task MaterialWithoutAGoal_HasNoViolations()
    {
        await using var page = await shell.OpenSignedInAsync("/themen", Narrow, prepare: browser => AnswerAsync(
            browser,
            [],
            new { id = Guid.NewGuid(), title = Material.LongWord, status = "Failed", failureReason = "Die KI war gerade nicht erreichbar.", createdAt = DateTime.UnixEpoch, learningGoalId = (Guid?)null }));

        await Assertions.Expect(page.Page.Locator(".material-loose")).ToContainTextAsync("Ohne Lernziel");
        await Assertions.Expect(page.Page.Locator(".material-loose")).ToContainTextAsync("Fehlgeschlagen");
        await CheckAsync(page.Page, "/themen with material without a goal");
    }

    [Fact]
    public async Task Directory_OfOneGoal_ByKeyboard()
    {
        await using var page = await shell.OpenSignedInAsync("/themen/verzeichnis", Narrow, prepare: browser => AnswerAsync(browser, []));
        var goal = page.Page.Locator("#directory-goal");
        await Assertions.Expect(page.Page.Locator(".directory-list").First).ToContainTextAsync("Photosynthese");
        await CheckAsync(page.Page, "/themen/verzeichnis with all goals");

        await ChooseNextAsync(goal);
        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/themen/verzeichnis?lernziel={Material.GoalId}");
        await Assertions.Expect(page.Page.Locator(".directory-list").First).ToContainTextAsync("Photosynthese");
        await ChooseNextAsync(goal);

        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/themen/verzeichnis?lernziel={Material.OtherGoalId}");
        await Assertions.Expect(goal).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".directory-status")).ToContainTextAsync("noch kein Material");
        await CheckAsync(page.Page, "/themen/verzeichnis with a goal without topics");
    }

    // The first arrow opens the list, nothing changes before Enter.
    private static async Task ChooseNextAsync(ILocator select)
    {
        var before = await select.InputValueAsync();
        await select.FocusAsync();
        await select.Page.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(select.Locator("option:checked")).ToBeFocusedAsync();
        await select.Page.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(select).ToHaveValueAsync(before);
        await select.Page.Keyboard.PressAsync("Enter");
    }

    // The first goal has the script, a pasted text comes back in the goal it was sent to.
    private static async Task AnswerAsync(IPage page, List<string> posted, params object[] more)
    {
        object[] documents = [Material.Document("Ready"), .. more];
        await Material.AnswerAsync(page, [documents], [Material.Topics]);
        await page.RouteAsync("**/api/content/documents", route =>
        {
            if (route.Request.Method != "POST")
            {
                return route.FallbackAsync();
            }

            posted.Add(route.Request.PostData ?? "");
            using var sent = JsonDocument.Parse(route.Request.PostData ?? "{}");
            var saved = new
            {
                id = Guid.NewGuid(),
                title = "Schleifen",
                status = "Ready",
                createdAt = DateTime.UtcNow,
                learningGoalId = sent.RootElement.GetProperty("learningGoalId").GetGuid(),
            };
            return route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 201,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(saved, JsonSerializerOptions.Web),
            });
        });
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways at {state}.");
        foreach (var target in await page.Locator("#material-goal, #directory-goal, .state-actions a").AllAsync())
        {
            Assert.True((await target.BoundingBoxAsync())!.Height >= 44, $"A target is too small at {state}.");
        }

        await AxeScan.AssertNoViolationsAsync(page, $"{state} at {Narrow} px");
    }
}