using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #517: a goal changes by keyboard alone, home follows, and leaving with changes asks first.
public sealed class GoalEditPageTests(WebShell shell)
{
    private static readonly string Path = $"/lernziele/{Material.GoalId}/bearbeiten";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Form_ReadsAtEveryWidth(int width)
    {
        await using var page = await OpenAsync([], width);

        await CheckAsync(page.Page, $"the form at {width} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, Path);

        // The question as well.
        await page.Page.Locator("#goal-goal").FillAsync("eine 1");
        await page.Page.GoBackAsync();
        await Assertions.Expect(page.Page.Locator("#goal-leave-heading")).ToBeFocusedAsync();
        await CheckAsync(page.Page, $"the question at {width} px");
    }

    // AC1, AC2, AC4: from the overview to the new plan without a mouse.
    [Fact]
    public async Task KeyboardAlone_ChangesTheExam_AndHomeShowsTheNewPlan()
    {
        var changed = new List<string>();
        await using var page = await shell.OpenSignedInAsync("/lernziele", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan(daysToExam: 5));
            await Material.AnswerGoalAsync(browser, changed);
        });
        var keys = page.Page.Keyboard;
        await page.Page.Locator(".goal-card a[href$='/bearbeiten']").First.FocusAsync();
        await keys.PressAsync("Enter");

        var name = page.Page.Locator("#goal-name");
        await Assertions.Expect(name).ToHaveValueAsync(new Regex("^Biologie-Klausur"));
        await name.FocusAsync();
        await keys.PressAsync("Control+A");
        await keys.TypeAsync("Bio");
        await keys.PressAsync("Tab");
        await keys.TypeAsync("Schulaufgabe");
        await keys.PressAsync("Enter");
        await page.Page.Locator("form button[type=submit]").FocusAsync();
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".goal-saved")).ToContainTextAsync("Deine Änderungen sind gespeichert.");
        using var sent = JsonDocument.Parse(changed[^1]);
        Assert.Equal("Bio", sent.RootElement.GetProperty("name").GetString());
        Assert.Equal("Schulaufgabe", sent.RootElement.GetProperty("examType").GetString());
        await CheckAsync(page.Page, "saved");

        // The next stop is the plan, asked for anew and without a question.
        var asked = page.Page.WaitForRequestAsync("**/api/planning/plan/today");
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Zu deinem Plan" })).ToBeFocusedAsync();
        await keys.PressAsync("Enter");
        await asked;
        await Assertions.Expect(page.Page.Locator(".plan-blocks")).ToContainTextAsync("Photosynthese");
        Assert.Equal(shell.Address + "/", page.Page.Url);
    }

    // AC3: Back is held, staying keeps the entries, discarding goes where Back would have gone.
    [Fact]
    public async Task Back_WithChanges_AsksFirst()
    {
        await using var page = await OpenAsync([], WebShell.PhoneWidth);
        var keys = page.Page.Keyboard;
        var name = page.Page.Locator("#goal-name");
        var question = page.Page.Locator("#goal-leave-heading");
        await name.FillAsync("Bio 2");

        await page.Page.GoBackAsync();
        await Assertions.Expect(question).ToBeFocusedAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + Path);
        await keys.PressAsync("Tab");
        await keys.PressAsync("Enter");
        await Assertions.Expect(question).ToHaveCountAsync(0);
        await Assertions.Expect(name).ToHaveValueAsync("Bio 2");
        await Assertions.Expect(name).ToBeFocusedAsync();

        await page.Page.GoBackAsync();
        await Assertions.Expect(question).ToBeFocusedAsync();
        await keys.PressAsync("Tab");
        await keys.PressAsync("Tab");
        await keys.PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/lernziele");
        await Assertions.Expect(page.Page.Locator(".goal-card")).ToHaveCountAsync(2);
    }

    // AC3: when the tab closes, the browser asks in its own words. Unchanged it doesn't.
    [Fact]
    public async Task ClosingTheTab_WithChanges_LetsTheBrowserAsk()
    {
        await using var page = await OpenAsync([], WebShell.DesktopWidth);
        var asked = new List<string>();
        page.Page.Dialog += async (_, dialog) =>
        {
            asked.Add(dialog.Type);
            await dialog.AcceptAsync();
        };
        await page.Page.ReloadAsync();
        await Assertions.Expect(page.Page.Locator("#goal-name")).ToBeVisibleAsync();
        Assert.Empty(asked);

        await page.Page.Locator("#goal-name").PressSequentiallyAsync("x");
        await page.Page.ReloadAsync();

        Assert.Equal(["beforeunload"], asked);
    }

    // The overview comes first, so Back has somewhere to go inside the app.
    private async Task<ShellPage> OpenAsync(List<string> changed, int width)
    {
        var page = await shell.OpenSignedInAsync("/lernziele", width, prepare: async browser =>
        {
            await Material.AnswerGoalListAsync(browser, Material.Goals);
            await Material.AnswerGoalAsync(browser, changed);
        });
        await page.Page.Locator(".goal-card a[href$='/bearbeiten']").First.PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator("#goal-name")).ToBeVisibleAsync();
        return page;
    }

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, state);
    }
}