using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #396: a block's session from plan to end by keyboard on phone and desktop, each state passes axe
public sealed class SessionRunnerPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    // WCAG 2.5.5 asks for 44 CSS pixels.
    private const float SmallestTarget = 44;

    private static string Path => $"/lernen/{Material.BlockId}";

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task NewTopic_FromThePlanToTheEnd_WithTheKeyboardOnly(int width)
    {
        List<string> calls = [];
        List<int> sizes = [];
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, sizes, cards: 2);
        });
        var heading = page.Page.Locator("#runner-heading");
        var legend = page.Page.Locator("legend");
        var feedback = page.Page.Locator("#feedback-heading");
        var next = page.Page.Locator(".quiz-feedback ~ .quiz-actions button");
        var learn = page.Page.Locator(".plan-block").Nth(1).Locator(".learn-link");

        await Assertions.Expect(learn).ToHaveTextAsync("Lernen zu „Lichtreaktion“");
        await Assertions.Expect(page.Page.Locator(".learn-link")).ToHaveCountAsync(3);
        await AssertCleanAsync(page.Page, "/ with learn links", width);
        await TabToAsync(page.Page, learn);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex($"{Regex.Escape(Path)}$"));
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Lernsession");
        await AssertStepAsync(page.Page, "Schritt 1 von 3: Neues Thema", "Neues Thema");
        await Assertions.Expect(page.Page.Locator(".summary-text p").First).ToHaveTextAsync("Die Lichtreaktion wandelt Licht in chemische Energie um.");
        Assert.Equal(["start", "advance 1"], Snapshot(calls, calls));
        await AssertCleanAsync(page.Page, "unit summary", width);
        await TabToAsync(page.Page, page.Page.Locator(".unit-actions button"));
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(legend).ToHaveTextAsync("Wo findet die Lichtreaktion statt?");
        await Assertions.Expect(legend).ToBeFocusedAsync();
        await AssertCleanAsync(page.Page, "check question", width);
        await TabToAsync(page.Page, page.Page.Locator("#option-0"));
        await page.Page.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(page.Page.GetByLabel("In den Thylakoiden")).ToBeCheckedAsync();
        await TabToAsync(page.Page, page.Page.Locator("button[type=submit]"));
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(feedback).ToBeFocusedAsync();
        await TabToAsync(page.Page, next);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("#unit-done-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".unit-tally")).ToHaveTextAsync("1 von 1 Checkfragen richtig.");
        await AssertCleanAsync(page.Page, "unit done", width);
        var goOn = page.Page.Locator(".runner-go-on");
        await Assertions.Expect(goOn).ToHaveTextAsync("Weiter zum Quiz");
        await TabToAsync(page.Page, goOn);
        await page.Page.Keyboard.PressAsync("Enter");

        await AssertStepAsync(page.Page, "Schritt 2 von 3: Quiz", "Quiz");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(legend).ToHaveTextAsync("Die Lichtreaktion braucht Licht.");
        await Assertions.Expect(page.Page.Locator(".block-quiz-progress")).ToHaveTextAsync("Frage 1 von 2");
        Assert.Equal([2], Snapshot(calls, sizes));
        await AssertCleanAsync(page.Page, "quiz", width);
        await TabToAsync(page.Page, page.Page.Locator("#option-0"));
        await page.Page.Keyboard.PressAsync("Space");
        await Assertions.Expect(page.Page.GetByLabel("Wahr")).ToBeCheckedAsync();
        await TabToAsync(page.Page, page.Page.Locator("button[type=submit]"));
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(feedback).ToBeFocusedAsync();
        await TabToAsync(page.Page, next);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(legend).ToHaveTextAsync("Wo läuft die Photosynthese ab?");
        await Assertions.Expect(legend).ToBeFocusedAsync();
        await TabToAsync(page.Page, page.Page.Locator("#option-0"));
        await page.Page.Keyboard.PressAsync("Space");
        await TabToAsync(page.Page, page.Page.Locator("button[type=submit]"));
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(feedback).ToBeFocusedAsync();
        await TabToAsync(page.Page, next);
        await Assertions.Expect(next).ToHaveTextAsync("Zum Ergebnis");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page.Locator("#block-quiz-done-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".block-quiz-tally")).ToHaveTextAsync("2 von 2 Fragen richtig.");
        await AssertCleanAsync(page.Page, "quiz done", width);
        await Assertions.Expect(goOn).ToHaveTextAsync("Session abschließen");
        await TabToAsync(page.Page, goOn);
        await page.Page.Keyboard.PressAsync("Enter");

        await AssertStepAsync(page.Page, "Schritt 3 von 3: Abschluss", "Abschluss");
        await Assertions.Expect(heading).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".session-result-title")).ToHaveTextAsync("Stark, alles richtig.");
        await Assertions.Expect(page.Page.Locator(".session-result-counts")).ToHaveTextAsync("3 von 3 Fragen richtig");
        await Assertions.Expect(page.Page.Locator(".session-result-cards")).ToHaveTextAsync("Du hast 2 Karten gelernt.");
        await Assertions.Expect(page.Page.Locator(".session-result-goal")).ToHaveTextAsync("Dein Tagesziel für heute ist noch offen.");
        await Assertions.Expect(page.Page.Locator(".session-result-topic")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Page.Locator(".runner-abort-button")).ToHaveCountAsync(0);
        await AssertCleanAsync(page.Page, "done", width);
        await AxeScan.AssertHeadingOrderAsync(page.Page, $"{Path} done at {width} px");
        await ReducedMotionTests.AssertStandsStillAsync(page.Page, $"{Path} done", width);
        Assert.Equal(["start", "advance 1", "advance 2", "complete"], Snapshot(calls, calls));

        // #405: one keypress from the closing screen into the next block
        var nextStep = page.Page.Locator(".session-result-next .learn-now-button");
        await Assertions.Expect(nextStep).ToHaveTextAsync(new Regex("^Nächsten Block lernen zu „"));
        await TabToAsync(page.Page, nextStep);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex($"/lernen/{Material.LongWordBlockId}$"));
        for (var i = 0; i < 50 && Snapshot(calls, calls).Count(call => call == "start") < 2; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, Snapshot(calls, calls).Count(call => call == "start"));
    }

    // #459: cards, then questions, then the new topic
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Review_ComesFirst_WithTheKeyboardOnly(int width)
    {
        List<string> calls = [], rated = [];
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await LearnCardsPageTests.AnswerCardsAsync(browser, rated, rounds: 2);
            await Material.AnswerSessionAsync(browser, calls, [], withReview: true);
        });
        var page = open.Page;
        var front = page.Locator("#card-front-heading");
        var again = page.Locator(".review-again button");

        await AssertStepAsync(page, "Schritt 1 von 4: Wiederholung", "Wiederholung");
        await Assertions.Expect(front).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".review-missing")).ToContainTextAsync("Ein Teil deiner Fragen ist gerade nicht erreichbar.");
        await AssertCleanAsync(page, "review with something missing", width);
        await AssertLargeEnoughAsync(again);
        await PressAsync(page, again);
        await Assertions.Expect(page.Locator(".review-missing")).ToHaveCountAsync(0);
        await Assertions.Expect(front).ToBeFocusedAsync();
        await AssertCleanAsync(page, "review card", width);

        for (var card = 0; card < 2; card++)
        {
            await PressAsync(page, page.Locator(".card-reveal"));
            await Assertions.Expect(page.Locator(".card-back")).ToBeFocusedAsync();
            await AssertCleanAsync(page, "turned review card", width);
            await PressAsync(page, page.Locator(".card-rate[data-rating=Good]"));
            await Assertions.Expect(page.Locator(".card-back")).ToHaveCountAsync(0);
        }

        Assert.Equal(2, rated.Count);
        Assert.All(rated, review => Assert.Contains(Material.SessionId.ToString(), review, StringComparison.Ordinal));
        await AnswerReviewQuestionAsync(page, width);
        await Assertions.Expect(page.Locator(".review-cards")).ToHaveTextAsync("Du hast 2 Karten gelernt.");
        await Assertions.Expect(page.Locator(".review-tally")).ToHaveTextAsync("1 von 1 Fragen richtig.");
        await AssertCleanAsync(page, "review done", width);
        await AxeScan.AssertHeadingOrderAsync(page, $"{Path} review done at {width} px");

        await PressAsync(page, page.Locator(".runner-go-on"));
        await AssertStepAsync(page, "Schritt 2 von 4: Neues Thema", "Neues Thema");
        await Assertions.Expect(page.Locator("#runner-heading")).ToBeFocusedAsync();
        Assert.Equal(["start", "review", "review quiz", "advance 1"], Snapshot(calls, calls));
    }

    // #459: Flashcards away, the session goes on without the cards
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Review_CardsDown_GoesOnWithoutThem_WithTheKeyboardOnly(int width)
    {
        List<string> calls = [];
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await LearnCardsPageTests.AnswerCardsAsync(browser);
            await browser.RouteAsync("**/api/flashcards/cards/today*", route => route.AbortAsync());
            await Material.AnswerSessionAsync(browser, calls, [], withReview: true);
        });
        var page = open.Page;
        var skip = page.Locator(".review-skip");

        await Assertions.Expect(page.Locator(".connection-problem")).ToContainTextAsync("Die Karten ließen sich gerade nicht laden.");
        await Assertions.Expect(skip).ToHaveTextAsync("Ohne Karten weiter");
        await AssertCleanAsync(page, "review without cards", width);
        await AssertLargeEnoughAsync(skip);
        await PressAsync(page, skip);

        await AnswerReviewQuestionAsync(page, width);
        await Assertions.Expect(page.Locator(".review-cards")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".review-tally")).ToHaveTextAsync("1 von 1 Fragen richtig.");
        Assert.Equal(["start", "review quiz"], Snapshot(calls, calls));
    }

    private static async Task AnswerReviewQuestionAsync(IPage page, int width)
    {
        await Assertions.Expect(page.Locator("legend")).ToHaveTextAsync("Wo sitzt das Chlorophyll?");
        await Assertions.Expect(page.Locator("legend")).ToBeFocusedAsync();
        await AssertCleanAsync(page, "review question", width);
        await TabToAsync(page, page.Locator("#option-0"));
        await page.Keyboard.PressAsync("Space");
        await PressAsync(page, page.Locator("button[type=submit]"));
        await Assertions.Expect(page.Locator("#feedback-heading")).ToBeFocusedAsync();
        await PressAsync(page, page.Locator(".quiz-feedback ~ .quiz-actions button"));
        await Assertions.Expect(page.Locator("#review-done-heading")).ToBeFocusedAsync();
    }

    private static async Task PressAsync(IPage page, ILocator target)
    {
        await TabToAsync(page, target);
        await page.Keyboard.PressAsync("Enter");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.True(box is { Width: >= SmallestTarget, Height: >= SmallestTarget }, $"{target} is only {box?.Width} x {box?.Height} px.");
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Abort_AsksFirst_WithTheKeyboardOnly(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, []);
        });
        var abort = page.Page.Locator(".runner-abort-button");
        var question = page.Page.Locator("#runner-confirm-heading");

        await AssertStepAsync(page.Page, "Schritt 1 von 3: Neues Thema", "Neues Thema");
        await TabToAsync(page.Page, abort);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(question).ToHaveTextAsync("Session jetzt abbrechen?");
        await Assertions.Expect(question).ToBeFocusedAsync();
        await AssertCleanAsync(page.Page, "abort question", width);
        await TabToAsync(page.Page, page.Page.Locator(".runner-keep"));
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(question).ToHaveCountAsync(0);
        await Assertions.Expect(abort).ToBeFocusedAsync();
        await AssertStepAsync(page.Page, "Schritt 1 von 3: Neues Thema", "Neues Thema");
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(question).ToBeFocusedAsync();
        await TabToAsync(page.Page, page.Page.Locator(".runner-abort-confirm"));
        await page.Page.Keyboard.PressAsync("Enter");

        await AssertStepAsync(page.Page, "Schritt 3 von 3: Abschluss", "Abschluss");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".session-result-title")).ToHaveTextAsync("Pause gemacht.");
        await Assertions.Expect(page.Page.Locator(".session-result-counts")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Page.Locator(".session-result-cards")).ToHaveCountAsync(0);
        await AssertCleanAsync(page.Page, "aborted", width);
        await AxeScan.AssertHeadingOrderAsync(page.Page, $"{Path} aborted at {width} px");
        Assert.Equal(["start", "advance 1", "abort"], Snapshot(calls, calls));
    }

    // #1317: the longest line about cards, the rest of the result stays
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Result_CardsUnknown_SaysSo_WithTheKeyboardOnly(int width)
    {
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, [], [], cards: null);
        });
        var page = open.Page;

        await PressAsync(page, page.Locator(".runner-abort-button"));
        await PressAsync(page, page.Locator(".runner-abort-confirm"));

        await Assertions.Expect(page.Locator(".session-result-cards")).ToHaveTextAsync(
            "Wie viele Karten du gelernt hast, lässt sich gerade nicht abrufen. Deine Bewertungen sind gespeichert.");
        await Assertions.Expect(page.Locator(".session-result-topic")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".session-result-next .learn-now-button")).ToBeVisibleAsync();
        await AssertCleanAsync(page, "result with unknown cards", width);
        await AxeScan.AssertHeadingOrderAsync(page, $"{Path} result with unknown cards at {width} px");
    }

    // no question left, the session still ends
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Quiz_WithoutQuestions_GoesOnToTheEnd_WithTheKeyboardOnly(int width)
    {
        List<string> calls = [];
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, [], withoutQuestions: true);
        });
        var page = open.Page;
        await PressAsync(page, page.Locator(".unit-actions button"));
        await Assertions.Expect(page.Locator("legend")).ToBeFocusedAsync();
        await TabToAsync(page, page.Locator("#option-0"));
        await page.Keyboard.PressAsync("Space");
        await PressAsync(page, page.Locator("button[type=submit]"));
        await Assertions.Expect(page.Locator("#feedback-heading")).ToBeFocusedAsync();
        await PressAsync(page, page.Locator(".quiz-feedback ~ .quiz-actions button"));
        await Assertions.Expect(page.Locator("#unit-done-heading")).ToBeFocusedAsync();
        await PressAsync(page, page.Locator(".runner-go-on"));

        await AssertStepAsync(page, "Schritt 2 von 3: Quiz", "Quiz");
        await Assertions.Expect(page.Locator("#runner-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".quiz-status[role=status]")).ToContainTextAsync("Zu diesem Thema gibt es gerade keine weiteren Fragen.");
        var complete = page.Locator(".runner-go-on");
        await Assertions.Expect(complete).ToHaveTextAsync("Session abschließen");
        await AssertCleanAsync(page, "quiz without questions", width);
        await AssertLargeEnoughAsync(complete);
        await PressAsync(page, complete);

        await AssertStepAsync(page, "Schritt 3 von 3: Abschluss", "Abschluss");
        await Assertions.Expect(page.Locator("#runner-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".session-result-title")).ToBeVisibleAsync();
        Assert.Equal(["start", "advance 1", "advance 2", "complete"], Snapshot(calls, calls));
    }

    // The heading names the step, the list marks it as the current one.
    private static async Task AssertStepAsync(IPage page, string heading, string current)
    {
        await Assertions.Expect(page.Locator("#runner-heading")).ToHaveTextAsync(heading);
        await Assertions.Expect(page.Locator(".runner-steps [aria-current=step]")).ToHaveTextAsync(current);
        await Assertions.Expect(page.Locator(".runner-steps [aria-current=step]")).ToHaveCountAsync(1);
    }

    private static async Task AssertCleanAsync(IPage page, string state, int width)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways ({state} at {width} px).");
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} {state} at {width} px");
    }

    // The stubs answer from the browser's threads and write under the lock of calls.
    private static List<T> Snapshot<T>(List<string> calls, List<T> list)
    {
        lock (calls)
        {
            return [.. list];
        }
    }

    // Presses Tab until the element has the focus, at most 40 times.
    private static async Task TabToAsync(IPage page, ILocator target)
    {
        for (var i = 0; i < 40; i++)
        {
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail($"Tab never reached {target}.");
    }
}