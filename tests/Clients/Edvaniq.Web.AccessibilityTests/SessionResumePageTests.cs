using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #397: reload, a lost connection and a second device, each state passes axe on phone and desktop
public sealed class SessionResumePageTests(WebShell shell)
{
    private static string Path => $"/lernen/{Material.BlockId}";

    // AC: a reload goes on at the step Planning kept, nothing is sent twice
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Reload_GoesOnAtTheRest(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, []);
        });
        var heading = page.Page.Locator("#runner-heading");
        await Assertions.Expect(heading).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");

        await page.Page.ReloadAsync();

        await Assertions.Expect(heading).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await Assertions.Expect(page.Page.Locator(".summary-text p").First).ToBeVisibleAsync();
        Assert.Equal(["start", "advance 1", "start"], Snapshot(calls));
        await AssertCleanAsync(page.Page, "reloaded", width);
    }

    // #1164: the reload lands on the open check question, the answered one is not asked again
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task ReloadDuringTheChecks_GoesOnAtTheOpenQuestion(int width)
    {
        List<string> calls = [], checks = [];
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, [], checks, twoChecks: true);
        });
        var check = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" });
        await page.Page.Locator(".unit-actions button").ClickAsync();
        await page.Page.GetByLabel("In den Thylakoiden").CheckAsync();
        await check.ClickAsync();
        await Assertions.Expect(page.Page.Locator("#feedback-heading")).ToContainTextAsync("Richtig! Gut gemacht.");

        await page.Page.ReloadAsync();

        await Assertions.Expect(page.Page.Locator("legend")).ToHaveTextAsync("Die Lichtreaktion braucht Wasser.");
        await Assertions.Expect(page.Page.Locator(".block-quiz-progress")).ToHaveTextAsync("Frage 2 von 2");
        await Assertions.Expect(page.Page.Locator(".summary-text")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Page.Locator("legend")).Not.ToBeFocusedAsync();
        await AssertCleanAsync(page.Page, "reloaded during the check questions", width);

        await page.Page.GetByLabel("Wahr").CheckAsync();
        await check.ClickAsync();
        await page.Page.Locator(".quiz-feedback ~ .quiz-actions button").ClickAsync();
        await Assertions.Expect(page.Page.Locator(".unit-tally")).ToHaveTextAsync("2 von 2 Checkfragen richtig.");
        await Assertions.Expect(page.Page.Locator("#unit-done-heading")).ToBeFocusedAsync();
        await AssertCleanAsync(page.Page, "result after the reload", width);

        await page.Page.ReloadAsync();

        await Assertions.Expect(page.Page.Locator(".unit-tally")).ToHaveTextAsync("2 von 2 Checkfragen richtig.");
        await Assertions.Expect(page.Page.Locator(".runner-go-on")).ToBeVisibleAsync();
        lock (calls)
        {
            Assert.Equal(["none", "made", "same", "same"], checks);
        }
    }

    // AC: offline a hint, the runner asks again and the abort goes in once it is back
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task NetworkLoss_AsksAgain_UntilItIsBack(int width)
    {
        List<string> calls = [];
        var offline = true;
        var lost = 0;
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, []);
            await browser.RouteAsync("**/api/planning/sessions/*/abort", async route =>
            {
                if (Volatile.Read(ref offline))
                {
                    Interlocked.Increment(ref lost);
                    await route.AbortAsync("internetdisconnected");
                    return;
                }

                await route.FallbackAsync();
            });
        });
        var status = page.Page.Locator(".runner-status");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await page.Page.Locator(".runner-abort-button").ClickAsync();
        await page.Page.Locator(".runner-abort-confirm").ClickAsync();

        await Assertions.Expect(status).ToContainTextAsync("Die Seite fragt von selbst weiter nach.");
        await AssertCleanAsync(page.Page, "asking again", width);

        Volatile.Write(ref offline, false);

        await Assertions.Expect(page.Page.Locator(".runner-back")).ToContainTextAsync("Die Verbindung steht wieder.", new() { Timeout = 15_000 });
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 3 von 3: Abschluss");
        await AssertCleanAsync(page.Page, "back online", width);
        Assert.True(Volatile.Read(ref lost) >= 1);
        Assert.Equal(["start", "advance 1", "abort"], Snapshot(calls));
    }

    // A88: another block's page leads to the running session, with a hint and focus on the heading
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task SecondDevice_LeadsToTheRunningSession(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync($"/lernen/{Material.LongWordBlockId}", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, []);
            await browser.RouteAsync("**/api/planning/sessions", async route =>
            {
                var asked = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("blockId").GetGuid();
                if (asked == Material.BlockId)
                {
                    await route.FallbackAsync();
                    return;
                }

                lock (calls)
                {
                    calls.Add("start elsewhere");
                }

                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = RunningElsewhere() });
            });
        });

        await Assertions.Expect(page.Page.Locator(".runner-other-session"))
            .ToContainTextAsync("Du hast schon eine Session offen, vielleicht auf einem anderen Gerät. Hier geht es mit ihr weiter.");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex($"{Regex.Escape(Path)}$"));
        Assert.Equal(["start elsewhere", "start", "advance 1"], Snapshot(calls));
        await AssertCleanAsync(page.Page, "sent to the running session", width);

        await page.Page.ReloadAsync();

        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await Assertions.Expect(page.Page.Locator(".runner-other-session")).ToHaveCountAsync(0);
    }

    // #402: material deleted during the quiz, the answer finds nothing and the page leads home
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task MaterialDeleted_LeadsHome_WithAHint_Once(int width)
    {
        List<string> calls = [];
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, calls, []);
            await browser.RouteAsync("**/api/assessment/check-questions", route => route.FulfillAsync(new() { Status = 404 }));
            await browser.RouteAsync($"**/api/planning/sessions/{Material.SessionId}", route => route.FulfillAsync(new()
            {
                Status = 200,
                ContentType = "application/json",
                Body = RunningElsewhere().Replace("\"running\"", "\"aborted\",\"topicRemoved\":true", StringComparison.Ordinal),
            }));
        });
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");

        await page.Page.Locator(".unit-actions button").ClickAsync();

        var note = page.Page.Locator(".session-ended-status");
        await Assertions.Expect(note).ToContainTextAsync("Deine Session ist beendet.");
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^Heute"));
        await Assertions.Expect(page.Page.Locator("h1")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(new Regex("^https?://[^/]+/$"));
        await Assertions.Expect(page.Page.Locator("#plan-heading")).ToBeVisibleAsync();
        await AssertCleanAsync(page.Page, "sent home", width);

        await page.Page.ReloadAsync();

        await Assertions.Expect(page.Page.Locator(".learn-now-button")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".session-ended-note")).ToHaveCountAsync(0);
    }

    private static string RunningElsewhere() => JsonSerializer.Serialize(new
    {
        id = Material.SessionId,
        blockId = Material.BlockId,
        topicId = Material.LightReactionId,
        kind = "learn",
        steps = new object[]
        {
            new { kind = "review", empty = true, questions = (int?)null },
            new { kind = "introductionUnit", empty = false, questions = (int?)null },
            new { kind = "quiz", empty = false, questions = (int?)2 },
        },
        currentStep = 1,
        outcome = "running",
        existing = true,
        bonus = false,
    });

    private static async Task AssertCleanAsync(IPage page, string state, int width)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways ({state} at {width} px).");
        await AxeScan.AssertNoViolationsAsync(page, $"{Path} {state} at {width} px");
    }

    // The stubs answer from the browser's threads and write under the lock of calls.
    private static List<string> Snapshot(List<string> calls)
    {
        lock (calls)
        {
            return [.. calls];
        }
    }
}