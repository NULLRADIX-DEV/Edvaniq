using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #552: the short test by keyboard alone, from the offer to the answers.
public sealed class PlacementTestPageTests(WebShell shell)
{
    private const int Narrow = 320;
    private const float SmallestTarget = 44;

    private static readonly string Path = $"/lernziele/{Material.GoalId}/kurztest";
    private static readonly string Directory = $"/themen/verzeichnis?lernziel={Material.GoalId}";

    private static readonly Guid Single = new(1, 0, 0, new byte[8]);
    private static readonly Guid Several = new(2, 0, 0, new byte[8]);

    [Theory]
    [InlineData(Narrow)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task KeyboardAlone_FromTheOfferToTheAnswers(int width)
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerAsync(browser, sent));
        var legend = page.Page.Locator("legend");
        var progress = page.Page.Locator(".placement-progress");
        var keys = page.Page.Keyboard;

        await Assertions.Expect(page.Page.Locator(".placement-rate-first")).ToBeVisibleAsync();
        await AssertCleanAsync(page.Page, "offer", width);
        await TabToAsync(page.Page, ".state-actions button");
        await keys.PressAsync("Enter");

        await Assertions.Expect(legend).ToBeFocusedAsync();
        await Assertions.Expect(progress).ToHaveTextAsync("Frage 1 von 2");
        await AssertCleanAsync(page.Page, "single choice", width);
        await AssertTargetsAsync(page.Page);
        await TabToAsync(page.Page, "#option-0");
        await keys.PressAsync("Space");
        await TabToAsync(page.Page, ".placement-save");
        await keys.PressAsync("Enter");

        await Assertions.Expect(progress).ToHaveTextAsync("Frage 2 von 2");
        await Assertions.Expect(legend).ToBeFocusedAsync();
        await AssertCleanAsync(page.Page, "multiple choice", width);
        await TabToAsync(page.Page, "#option-0");
        await keys.PressAsync("Space");
        await TabToAsync(page.Page, "#option-2");
        await keys.PressAsync("Space");
        await TabToAsync(page.Page, ".placement-save");
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".placement-done")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".placement-mark").First).ToBeHiddenAsync();
        await AssertCleanAsync(page.Page, "done", width);
        await TabToAsync(page.Page, ".placement-results summary");
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".placement-mark").First).ToBeVisibleAsync();
        await AssertCleanAsync(page.Page, "answers", width);
        await AxeScan.AssertHeadingOrderAsync(page.Page, $"{Path} answers at {width} px");
        Assert.Equal(2, sent.Count);
    }

    // #569: the end is reached at the second try, and leaving is asked about on the way
    [Fact]
    public async Task TheFocus_ComesBackToTheAnswer_AndFollowsToTheEnd()
    {
        var failing = true;
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await AnswerAsync(browser, []);
            await browser.RouteAsync("**/api/assessment/quizzes/placement", route => FulfillAsync(route, Quiz("started", Questions(finished: false)[0])));
            await browser.RouteAsync("**/api/assessment/quizzes/placement/finish", route =>
                failing ? route.FulfillAsync(new RouteFulfillOptions { Status = 500 }) : FulfillAsync(route, Quiz("finished", Questions(finished: true)[0])));
        });
        var keys = page.Page.Keyboard;
        var answer = page.Page.Locator("#option-0");
        var question = page.Page.Locator("#leave-heading");
        await page.Page.Locator(".state-actions button").PressAsync("Enter");
        await answer.PressAsync("Space");

        await page.Page.Locator(".shell-brand").PressAsync("Enter");
        await Assertions.Expect(question).ToBeFocusedAsync();
        await keys.PressAsync("Escape");
        await Assertions.Expect(question).ToHaveCountAsync(0);
        await Assertions.Expect(page.Page.Locator(".shell-brand")).ToBeFocusedAsync();
        await answer.FocusAsync();
        await page.Page.EvaluateAsync("() => Blazor.navigateTo('/plan')");
        await Assertions.Expect(question).ToBeFocusedAsync();
        await keys.PressAsync("Tab");
        await keys.PressAsync("Enter");
        await Assertions.Expect(question).ToHaveCountAsync(0);
        await Assertions.Expect(answer).ToBeFocusedAsync();

        await page.Page.Locator(".placement-save").PressAsync("Enter");
        var again = page.Page.Locator(".state-actions button");
        await Assertions.Expect(page.Page.Locator(".placement-status")).ToContainTextAsync("nicht abschließen");
        failing = false;
        await again.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator(".placement-done")).ToBeFocusedAsync();
    }

    // The place is kept, so nothing below moves when the link arrives.
    [Theory]
    [InlineData(Narrow)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task TheLink_TakesNoRoomOfItsOwn(int width)
    {
        Assert.Equal(await TopOfTheListAsync("unavailable", width), await TopOfTheListAsync("available", width));
    }

    private async Task<float> TopOfTheListAsync(string status, int width)
    {
        await using var page = await shell.OpenSignedInAsync(Directory, width, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await browser.RouteAsync("**/api/assessment/quizzes/placement?**", route => FulfillAsync(route, Quiz(status)));
        });
        await Assertions.Expect(page.Page.Locator(".assessment-link")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".placement-link")).ToHaveCountAsync(status == "available" ? 1 : 0);
        if (status == "available" && width == WebShell.DesktopWidth)
        {
            Assert.Equal((await page.Page.Locator(".assessment-link").BoundingBoxAsync())!.Y, (await page.Page.Locator(".placement-link").BoundingBoxAsync())!.Y);
        }

        await ReflowTests.AssertFitsAsync(page.Page, $"{Directory} with a short test {status} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Directory} with a short test {status} at {width} px");
        return (await page.Page.Locator(".directory-list").First.BoundingBoxAsync())!.Y;
    }

    internal static async Task AnswerAsync(IPage page, List<string> sent)
    {
        await Material.AnswerPlanAsync(page, Material.Plan());
        await Material.AnswerAsync(page, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        await page.RouteAsync("**/api/assessment/quizzes/placement?**", route => FulfillAsync(route, Quiz("available")));
        await page.RouteAsync("**/api/assessment/quizzes/placement", route => FulfillAsync(route, Quiz("started", Questions(finished: false))));
        await page.RouteAsync("**/api/assessment/quizzes/placement/finish", route => FulfillAsync(route, Quiz("finished", Questions(finished: true))));
        await page.RouteAsync("**/api/assessment/quizzes/placement/questions/*/answer", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
        });
    }

    private static object Quiz(string status, params object[] questions) => new { learningGoalId = Material.GoalId, status, questions };

    private static object[] Questions(bool finished) =>
    [
        Question(Single, "singleChoice", $"Wo findet die Lichtreaktion statt, {Material.LongWord}?", ["Im Zellkern", "In den Thylakoiden"], finished ? ([0], [1]) : null),
        Question(Several, "multipleChoice", "Was braucht die Photosynthese?", ["Licht", "Sauerstoff", "Wasser"], finished ? ([0, 2], [0, 2]) : null),
    ];

    private static object Question(Guid id, string type, string text, string[] options, (int[] Chosen, int[] Right)? result) => new
    {
        id,
        questionId = id,
        type,
        text,
        options,
        documentId = Material.DocumentId,
        answered = result is not null,
        result = result is { } graded
            ? new { correct = graded.Chosen.SequenceEqual(graded.Right), chosen = graded.Chosen, answers = graded.Right, explanation = "So steht es im Skript." }
            : null,
    };

    private static async Task AssertTargetsAsync(IPage page)
    {
        foreach (var target in await page.Locator(".quiz-options label, .placement-actions button, .placement-later").AllAsync())
        {
            var box = (await target.BoundingBoxAsync())!;
            Assert.True(box.Height >= SmallestTarget, $"{await target.InnerTextAsync()} is {box.Height} px high.");
        }
    }

    private static async Task AssertCleanAsync(IPage page, string state, int width)
    {
        await ReflowTests.AssertFitsAsync(page, $"{Path} {state} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} {state} at {width} px");
    }

    private static async Task TabToAsync(IPage page, string selector)
    {
        for (var i = 0; i < 40; i++)
        {
            if (await page.Locator(selector).EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail($"Tab never reached {selector}.");
    }

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });
}