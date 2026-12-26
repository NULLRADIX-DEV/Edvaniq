using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #354: formulas are set under the policy of the server, on a phone too, a broken one stays text.
public sealed class FormulaPageTests(WebShell shell)
{
    private const int NarrowWidth = 320;

    private const string Font = "stix-two-math.woff2";

    internal const string Summary = """
        Die Hälfte ist $\frac{1}{2}$, das kostet 5 $ und 10 $. Kaputt: $\frac{1}$.

        $$x_{1,2} = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}$$

        \[\sum_{k=1}^{n} x^{k} = a + a^{2} + a^{3} + a^{4} + a^{5} + a^{6} + a^{7} + a^{8} + a^{9} + a^{10} + a^{11} + a^{12} + \ldots + a^{40} + a^{41} + a^{42} + a^{43} + a^{44} + a^{45} + a^{46} + a^{47} + a^{48} + a^{49}\]
        """;

    // Numerator above denominator, plain HTML elements of the same name don't do that
    private const string IsSet = """
        host => {
            const fraction = host.shadowRoot.querySelector('mfrac');
            const [top, bottom] = [...fraction.children].map(part => part.getBoundingClientRect());
            return fraction.namespaceURI.endsWith('MathML') && top.height > 0 && top.bottom <= bottom.top + 1;
        }
        """;

    [Theory]
    [InlineData(NarrowWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Summary_SetsFormulas_AndScrollsALongOneByKeyboard(int width)
    {
        var watch = new PlainText.Watch();
        await using var page = await OpenSummaryAsync(watch, width, Summary);
        var text = page.Page.Locator(".summary-text");
        await Assertions.Expect(text.Locator("math-formula")).ToHaveCountAsync(3);
        await Assertions.Expect(text.Locator("math")).ToHaveCountAsync(3);
        await Assertions.Expect(text).ToContainTextAsync("das kostet 5 $ und 10 $. Kaputt: $\\frac{1}$.");
        Assert.True(await text.Locator("math-formula").Nth(0).EvaluateAsync<bool>(IsSet), "The fraction in the text is not set.");
        Assert.True(await text.Locator("math-formula").Nth(1).EvaluateAsync<bool>(IsSet), "The fraction in the block is not set.");

        await PlainText.AssertNothingRanAsync(page, watch, "main");
        Assert.Empty(page.PolicyViolations);
        Assert.Contains(page.Requests, url => url.EndsWith(Font, StringComparison.Ordinal));
        Assert.All(page.Requests.Where(url => url.StartsWith("http", StringComparison.Ordinal)), url => Assert.StartsWith(shell.Address, url));
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"a summary with formulas at {width} px");

        if (width == NarrowWidth)
        {
            var wide = text.Locator(".formula-block").Last;
            await wide.FocusAsync();
            await page.Page.Keyboard.PressAsync("ArrowRight");
            await page.Page.WaitForFunctionAsync("() => document.activeElement.scrollLeft > 0");
            await AssertNoSidewaysScrollAsync(page.Page);
        }
    }

    [Fact]
    public async Task PageWithoutFormula_LoadsNeitherFontNorScript()
    {
        await using var page = await OpenSummaryAsync(new PlainText.Watch(), WebShell.DesktopWidth, "Das kostet 5 $ und 10 $.");
        await Assertions.Expect(page.Page.Locator(".summary-text")).ToContainTextAsync("10 $");

        Assert.DoesNotContain(page.Requests, url => url.EndsWith(Font, StringComparison.Ordinal) || url.EndsWith("/formula.js", StringComparison.Ordinal));
    }

    // Blazor changes the question while a formula stands.
    [Fact]
    public async Task Quiz_ChangesFormulasWithTheQuestion_AndNamesThem()
    {
        var watch = new PlainText.Watch();
        (string Text, string[] Options)[] questions =
        [
            ("Was ist $\\frac{1}{2}$ von 4?", ["$\\frac{4}{2}$", "$x^2$", "$\\sum_{k=1}^{n} k = \\frac{n^2 + n}{2}$"]),
            ("Was ist $x = \\frac{-b + \\sqrt{b^2 - 4ac}}{2a}$?", ["$x = \\frac{-b - \\sqrt{b^2 - 4ac}}{2a}$", "Text", "$\\sqrt{2}$"]),
            ("Was ist die Hälfte?", ["Text", "$\\frac{1}{2}$", "Mehr"]),
            ("Und $\\frac{5}{6}$?", ["$\\frac{7}{8}$", "$\\frac{9}{10}$", "Mehr"]),
        ];
        await using var page = await OpenQuizAsync(watch, questions);

        foreach (var (text, options) in questions)
        {
            await page.Page.WaitForFunctionAsync("text => document.querySelector('legend')?.textContent === text", text);
            var formulas = page.Page.Locator(".quiz-form math-formula");
            await Assertions.Expect(formulas).ToHaveCountAsync(options.Append(text).Count(part => part.Contains('$')));
            await Assertions.Expect(page.Page.Locator(".quiz-form math")).ToHaveCountAsync(await formulas.CountAsync());
            Assert.All(await formulas.EvaluateAllAsync<string[]>("""
                all => all.map(host => {
                    const drawn = [...host.shadowRoot.querySelectorAll('mn')].map(part => part.textContent).join();
                    return drawn === (host.textContent.match(/\d+/g) ?? []).join() && host.shadowRoot.childNodes.length === 1 ? '' : host.textContent;
                })
                """), Assert.Empty);
            Assert.True(await formulas.EvaluateAllAsync<bool>(
                "all => all.every(host => host.getBoundingClientRect().right <= host.closest('li, fieldset').getBoundingClientRect().right)"), "A formula is cut off.");
            await AssertNoSidewaysScrollAsync(page.Page);
            if (text == questions[0].Text)
            {
                await AxeScan.AssertNoViolationsAsync(page.Page, "a question with formulas at 320 px");
                await Assertions.Expect(page.Page.GetByRole(AriaRole.Radio, new PageGetByRoleOptions { Name = "Bruch: 4 durch 2", Exact = true })).ToHaveCountAsync(1);
            }

            await page.Page.Locator("label[for=option-0]").ClickAsync();
            await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Antwort prüfen" }).ClickAsync();
            await Assertions.Expect(page.Page.Locator(".quiz-explanation math")).ToHaveCountAsync(1);
            if (text != questions[^1].Text)
            {
                await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Nächste Frage" }).ClickAsync();
            }
        }

        Assert.DoesNotContain(watch.Errors, error => !error.Contains("Content Security Policy", StringComparison.Ordinal));
    }

    private Task<ShellPage> OpenSummaryAsync(PlainText.Watch watch, int width, string text) =>
        shell.OpenSignedInAsync($"/themen/{Material.TopicId}/zusammenfassung", width, prepare: async browser =>
        {
            watch.On(browser);
            await AnswerSummaryAsync(browser, text);
        }, reloading: watch.Reset);

    internal static async Task AnswerSummaryAsync(IPage browser, string text)
    {
        await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        await browser.RouteAsync("**/api/content/topics/*/summaries/standard", route => PlainText.FulfillAsync(route, new
        {
            topicId = Material.TopicId,
            length = "standard",
            status = "ready",
            text = text.ReplaceLineEndings("\n"),
            failureCode = (string?)null,
            aiGenerated = true,
            createdAt = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc),
            sources = Array.Empty<object>(),
        }));
    }

    private Task<ShellPage> OpenQuizAsync(PlainText.Watch watch, (string Text, string[] Options)[] questions)
    {
        var asked = 0;
        return shell.OpenSignedInAsync($"/themen/{Material.TopicId}/ueben", NarrowWidth, prepare: async browser =>
        {
            watch.On(browser);
            await Material.AnswerAsync(browser, documents: [Array.Empty<object>()], topics: [Material.Topics]);
            await browser.RouteAsync("**/api/assessment/attempts", route =>
            {
                var (text, options) = questions[Math.Min(asked++, questions.Length - 1)];
                return PlainText.FulfillAsync(route, new
                {
                    id = Guid.NewGuid(),
                    topicId = Material.TopicId,
                    questionId = Guid.NewGuid(),
                    text,
                    options,
                    difficulty = 1,
                }, 201);
            });
            await browser.RouteAsync("**/api/assessment/attempts/*/answer", route => PlainText.FulfillAsync(route, new
            {
                id = Guid.NewGuid(),
                topicId = Material.TopicId,
                questionId = Guid.NewGuid(),
                option = 0,
                correct = true,
                answer = 0,
                explanation = "Weil $a = b$ gilt.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            }));
        }, reloading: () =>
        {
            asked = 0;
            watch.Reset();
        });
    }

    private static async Task AssertNoSidewaysScrollAsync(IPage page)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page is {overflow} px wider than the screen.");
    }
}