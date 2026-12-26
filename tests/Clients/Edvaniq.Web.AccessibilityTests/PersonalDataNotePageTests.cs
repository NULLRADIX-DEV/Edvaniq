using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #315: the personal data note is tied to its field and passes axe on a phone
public sealed class PersonalDataNotePageTests(WebShell shell)
{
    private const string Note = "Schreib hier nichts Persönliches hinein";

    [Fact]
    public async Task GoalAssistant_TiesTheNoteToTheGoal()
    {
        await using var page = await shell.OpenSignedInAsync("/lernziele/neu", WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerGoalsAsync(browser, []));
        await page.Page.Locator("#goal-kind-FreeLearning").CheckAsync();
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Weiter", Exact = true }).ClickAsync();

        var goal = page.Page.Locator("#goal-goal");
        await Assertions.Expect(goal).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex(Note));
        await Assertions.Expect(page.Page.Locator("#goal-goal-note")).ToBeVisibleAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/lernziele/neu with the note at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task TopicDirectory_TiesTheNoteToANewTopic()
    {
        await using var page = await shell.OpenSignedInAsync("/themen/verzeichnis", WebShell.PhoneWidth, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await Material.AnswerGoalListAsync(browser, Material.Goals);
        });

        await page.Page.Locator("#topic-add-toggle").PressAsync("Enter");
        var name = page.Page.Locator("#topic-add-name");
        await Assertions.Expect(name).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex(Note));
        await Assertions.Expect(page.Page.Locator("#topic-add-note")).ToBeVisibleAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen/verzeichnis with the note at {WebShell.PhoneWidth} px");
    }
}