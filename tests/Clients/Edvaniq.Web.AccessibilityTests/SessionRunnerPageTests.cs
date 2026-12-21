using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #396: a block's session from plan to end by keyboard on phone and desktop, each state passes axe
public sealed class SessionRunnerPageTests(WebShell shell)
{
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
            await Material.AnswerSessionAsync(browser, calls, sizes);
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
        await Assertions.Expect(page.Page.Locator(".session-result-title")).ToHaveTextAsync("Stark, fast alles richtig.");
        await Assertions.Expect(page.Page.Locator(".session-result-counts")).ToHaveTextAsync("3 von 3 richtig");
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
        await Assertions.Expect(page.Page.Locator(".session-result-counts")).ToHaveTextAsync("0 von 0 richtig");
        await AssertCleanAsync(page.Page, "aborted", width);
        await AxeScan.AssertHeadingOrderAsync(page.Page, $"{Path} aborted at {width} px");
        Assert.Equal(["start", "advance 1", "abort"], Snapshot(calls, calls));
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