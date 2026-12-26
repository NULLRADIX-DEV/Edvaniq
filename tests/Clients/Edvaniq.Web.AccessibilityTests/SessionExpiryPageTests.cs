using System.Net;

using Edvaniq.Testing;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #197: the login ends on the server while someone works. The next call gets 401 from the real web host, the shell says
// so in German with the way to the login, and after the login the page is back with what was not sent yet.
public sealed class SessionExpiryPageTests(WebShell shell)
{
    private static string QuizPath => $"/themen/{Material.TopicId}/ueben";

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task PastedText_SurvivesTheLogin_AndTheWayBack(int width)
    {
        var ended = false;
        await using var page = await shell.OpenSignedInAsync("/themen", width, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);

            // While the login is ended, the paste goes to the real web host.
            await browser.RouteAsync("**/api/content/documents", route =>
                ended && route.Request.Method == "POST" ? route.ContinueAsync() : route.FallbackAsync());
        });
        await Material.OpenFormAsync(page.Page);
        await Material.ConfirmAsync(page.Page);
        await page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true }).FillAsync("Die Lichtreaktion läuft in den Thylakoiden ab.");

        ended = await EndLoginAsync(page);
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).ClickAsync();

        var notice = page.Page.Locator(".session-ended");
        await Assertions.Expect(notice).ToContainTextAsync("Deine Anmeldung ist abgelaufen.");
        await Assertions.Expect(page.Page.Locator(".material-status")).ToContainTextAsync("Dein Text ist noch nicht angekommen.");
        Assert.DoesNotMatch("""\d{3}|Exception|http|/api/""", await notice.InnerTextAsync());
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with a login that ran out at {width} px");

        await SignInAgainAsync(page, "/themen");
        ended = false;

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/themen");
        await Assertions.Expect(page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true }))
            .ToHaveValueAsync("Die Lichtreaktion läuft in den Thylakoiden ab.");
        await Assertions.Expect(page.Page.Locator(".paste-status[role=alert]")).ToContainTextAsync("Dein Text von vorhin ist noch da.");
        await Assertions.Expect(notice).ToBeEmptyAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"/themen with the text back at {width} px");
    }

    // #532: the login leads back to the goal that was open.
    [Fact]
    public async Task ChosenGoal_SurvivesTheLogin()
    {
        var path = $"/themen?lernziel={Material.OtherGoalId}";
        var ended = false;
        await using var page = await shell.OpenSignedInAsync(path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
            await browser.RouteAsync("**/api/content/documents", route =>
                ended && route.Request.Method == "POST" ? route.ContinueAsync() : route.FallbackAsync());
        });
        await Material.ConfirmAsync(page.Page);
        await page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true }).FillAsync("Eine Schleife wiederholt Anweisungen.");
        ended = await EndLoginAsync(page);
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).ClickAsync();

        await SignInAgainAsync(page, path);
        ended = false;

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Page.GetByLabel("Lernziel")).ToHaveValueAsync(Material.OtherGoalId.ToString());
        await Assertions.Expect(page.Page.GetByLabel("Text", new PageGetByLabelOptions { Exact = true })).ToHaveValueAsync("Eine Schleife wiederholt Anweisungen.");
    }

    // The answer that met the ended login never reached Assessment. Back from the login it goes to the same attempt,
    // which Assessment grades once.
    [Fact]
    public async Task OpenAnswer_GoesToTheSameAttempt_AfterTheLogin()
    {
        var ended = false;
        var answers = new List<(string Url, bool Ended)>();
        await using var page = await shell.OpenSignedInAsync(QuizPath, WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerQuizAsync(browser);
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route =>
            {
                lock (answers)
                {
                    answers.Add((route.Request.Url, ended));
                }

                return ended ? route.ContinueAsync() : route.FallbackAsync();
            });
        });
        await page.Page.GetByLabel("In den Thylakoiden").CheckAsync();
        var check = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" });

        ended = await EndLoginAsync(page);
        await check.ClickAsync();

        await Assertions.Expect(page.Page.Locator(".session-ended")).ToContainTextAsync("Deine Anmeldung ist abgelaufen.");
        await Assertions.Expect(page.Page.Locator("form [role=alert]")).ToContainTextAsync("Deine Antwort ist noch nicht angekommen.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{QuizPath} with a login that ran out at {WebShell.PhoneWidth} px");

        await SignInAgainAsync(page, QuizPath);
        ended = false;

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + QuizPath);
        await Assertions.Expect(page.Page.GetByLabel("In den Thylakoiden")).ToBeCheckedAsync();
        await check.ClickAsync();

        await Assertions.Expect(page.Page.Locator("#feedback-heading")).ToContainTextAsync("Richtig! Gut gemacht.");
        Assert.Equal(2, answers.Count);
        Assert.Equal(answers[0].Url, answers[1].Url);
        Assert.Equal([true, false], answers.Select(answer => answer.Ended));
    }

    // #398: in a session the unit goes on with the same check question, on phone and desktop
    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task SessionUnit_GoesOnAtTheOpenQuestion_AfterTheLogin(int width)
    {
        List<string> calls = [], checks = [];
        var (ended, answers) = (false, new List<bool>());
        var path = $"/lernen/{Material.BlockId}";
        await using var page = await shell.OpenSignedInAsync(path, width, prepare: async browser =>
        {
            await PrepareSessionAsync(browser, calls, () => ended, answers, checks);
        });
        await page.Page.Locator(".unit-actions button").ClickAsync();
        await AnswerAcrossTheLoginAsync(page, path, "In den Thylakoiden", value => ended = value);

        await Assertions.Expect(page.Page.Locator("#feedback-heading")).ToContainTextAsync("Richtig! Gut gemacht.");
        await page.Page.Locator(".quiz-feedback ~ .quiz-actions button").ClickAsync();
        await Assertions.Expect(page.Page.Locator(".unit-tally")).ToHaveTextAsync("1 von 1 Checkfragen richtig.");
        lock (calls)
        {
            Assert.Equal(["none", "made", "same"], checks);
        }

        Assert.Equal([true, false], answers);
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task SessionQuiz_GoesOnAtTheOpenQuestion_AfterTheLogin(int width)
    {
        List<string> calls = [];
        var (ended, answers) = (false, new List<bool>());
        var path = $"/lernen/{Material.LongWordBlockId}";
        await using var page = await shell.OpenSignedInAsync(
            path, width, prepare: browser => PrepareSessionAsync(browser, calls, () => ended, answers));
        await AnswerAcrossTheLoginAsync(page, path, "Wahr", value => ended = value);

        await Assertions.Expect(page.Page.Locator("#feedback-heading")).ToContainTextAsync("Richtig! Gut gemacht.");
        Assert.Equal([true, false], answers);
    }

    // While the login is ended, answers go to the real web host and meet its 401
    private static async Task PrepareSessionAsync(IPage browser, List<string> calls, Func<bool> ended, List<bool> answers, List<string>? checks = null)
    {
        await Material.AnswerPlanAsync(browser, Material.Plan());
        await Material.AnswerSessionAsync(browser, calls, [], checks);
        await browser.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            lock (answers)
            {
                answers.Add(ended());
            }

            return ended() ? route.ContinueAsync() : route.FallbackAsync();
        });
    }

    private async Task AnswerAcrossTheLoginAsync(ShellPage page, string path, string option, Action<bool> end)
    {
        var check = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" });
        await page.Page.GetByLabel(option).CheckAsync();
        end(await EndLoginAsync(page));
        await check.ClickAsync();

        await Assertions.Expect(page.Page.Locator(".session-ended")).ToContainTextAsync("Deine Anmeldung ist abgelaufen.");
        await Assertions.Expect(page.Page.Locator(".quiz-form [role=alert]")).ToContainTextAsync("Deine Antwort ist noch nicht angekommen.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{path} with a login that ran out");

        await SignInAgainAsync(page, path);
        end(false);

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Page.GetByLabel(option)).ToBeCheckedAsync();
        await Assertions.Expect(page.Page.Locator("legend")).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".quiz-form [role=alert]")).ToContainTextAsync("Deine Frage von vorhin ist noch offen.");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{path} back from the login");
        await check.ClickAsync();
    }

    // Ends the login on the server, as a logout in another tab does. The page's cookie is refused from then on.
    private static async Task<bool> EndLoginAsync(ShellPage page)
    {
        var url = page.Page.Url;
        var logout = await page.Page.Context.APIRequest.DeleteAsync(new Uri(new Uri(url), "/session").ToString());
        Assert.Equal((int)HttpStatusCode.NoContent, logout.Status);
        return true;
    }

    private async Task SignInAgainAsync(ShellPage page, string back)
    {
        await page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Neu anmelden" }).ClickAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/login?returnUrl=" + Uri.EscapeDataString(back));
        await Assertions.Expect(page.Page.Locator(".login-ended")).ToContainTextAsync("Nach dem Anmelden geht es dort weiter");

        await page.Page.GetByLabel("E-Mail oder Name").FillAsync(StubService.UserName);
        await page.Page.GetByLabel("Passwort").FillAsync(StubService.Password);
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Anmelden" }).ClickAsync();
    }
}