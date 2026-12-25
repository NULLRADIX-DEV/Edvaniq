using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #425: the views one learns with, each in the states one meets on the way
public sealed class CoreViewTests(WebShell shell)
{
    private const int Narrow = 320;

    private const string Text = """
        Die binäre Suche halbiert den Suchbereich.

        ```python
        def binaere_suche(liste, wert):
            links, rechts = 0, len(liste) - 1  # die Grenzen des Suchbereichs, beide gehören dazu
        ```
        """;

    private static readonly Guid SectionId = Guid.Parse("9d0e1f2a-3b4c-4d5e-8f6a-7b8c9d0e1f2a");

    private static readonly string Summary = $"/themen/{Material.TopicId}/zusammenfassung";

    private static readonly string Quiz = $"/themen/{Material.TopicId}/ueben";

    private static readonly string Runner = $"/lernen/{Material.BlockId}";

    private static readonly Dictionary<string, (string Path, Func<IPage, Task> Prepare, Func<IPage, Task> Reach)> States = new()
    {
        ["home"] = ("/", browser => Material.AnswerPlanAsync(browser, Material.Plan()), page => SeeAsync(page, ".plan-blocks")),
        ["week"] = ("/plan", browser => Material.AnswerWeekAsync(browser, Material.Week()), page => SeeAsync(page, ".week-days")),
        ["summary with code and sources"] = (Summary, AnswerSourcesAsync, async page =>
        {
            await SeeAsync(page, ".summary-text pre");
            await page.Locator(".source-toggle").First.PressAsync("Enter");
            await SeeAsync(page, ".source-window");
        }
        ),
        ["cards with an open one"] = ($"/karten?thema={Material.TopicId}", CardListPageTests.AnswerAsync, async page =>
        {
            await page.Locator(".card-front button").First.PressAsync("Enter");
            await SeeAsync(page, ".card-answer .source");
        }
        ),
        ["question"] = (Quiz, browser => Material.AnswerQuizAsync(browser), page => SeeAsync(page, "legend")),
        ["answered question"] = (Quiz, browser => Material.AnswerQuizAsync(browser), page => AnswerAsync(page, 0)),
        ["card"] = (LearnCardsPageTests.Path, browser => LearnCardsPageTests.AnswerCardsAsync(browser), page => SeeAsync(page, ".card-reveal")),
        ["turned card"] = (LearnCardsPageTests.Path, browser => LearnCardsPageTests.AnswerCardsAsync(browser), async page =>
        {
            await page.Locator(".card-reveal").PressAsync("Enter");
            await SeeAsync(page, ".card-rating");
        }
        ),
        ["runner with the summary"] = (Runner, AnswerSessionAsync, page => SeeAsync(page, ".summary-text p")),
        ["runner with a question"] = (Runner, AnswerSessionAsync, ToQuestionAsync),
        ["runner with an answered question"] = (Runner, AnswerSessionAsync, async page =>
        {
            await ToQuestionAsync(page);
            await AnswerAsync(page, 0);
        }
        ),
        ["runner asking to break off"] = (Runner, AnswerSessionAsync, AskAbortAsync),
        ["result"] = (Runner, AnswerSessionAsync, async page =>
        {
            await AskAbortAsync(page);
            await page.Locator(".runner-abort-confirm").PressAsync("Enter");
            await SeeAsync(page, ".session-result-topics");
        }
        ),
    };

    public static TheoryData<string> Names { get; } = [.. States.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task View_IsAccessible(string name)
    {
        var (path, prepare, reach) = States[name];
        await using var open = await shell.OpenSignedInAsync(path, WebShell.PhoneWidth, prepare: prepare);
        var page = open.Page;
        await reach(page);

        await ReflowTests.AssertTabWalkAsync(page, name);
        foreach (var width in new[] { WebShell.PhoneWidth, WebShell.DesktopWidth })
        {
            await page.SetViewportSizeAsync(width, 800);
            await AxeScan.AssertNoViolationsAsync(page, $"{name} at {width} px");
        }

        await AxeScan.AssertHeadingOrderAsync(page, name);
        await page.SetViewportSizeAsync(Narrow, 800);
        await ReflowTests.AssertFitsAsync(page, $"{name} at {Narrow} px");

        await page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        foreach (var width in new[] { WebShell.PhoneWidth, WebShell.DesktopWidth })
        {
            await page.SetViewportSizeAsync(width, 800);
            await ReflowTests.AssertFitsAsync(page, $"{name} at {width} px with large text");
        }

        await ReducedMotionTests.AssertStandsStillAsync(page, name, WebShell.DesktopWidth);
    }

    public static TheoryData<string, string, string> Retries { get; } = new()
    {
        { "summary", "**/api/content/topics/*/summaries/*", "main h1" },
        { "source", "**/api/content/documents", "main h1" },
        { "passage", "**/api/content/sections/*/original", "main h1" },
        { "question", "**/api/assessment/attempts", "legend" },
        { "cards", "**/api/flashcards/cards/today*", "#card-front-heading" },
        { "runner start", "**/api/planning/sessions", "#runner-heading" },
        { "runner summary", "**/api/content/topics/*/summaries/*", "#runner-heading" },
        { "runner checks", "**/api/assessment/check-questions", "legend" },
        { "runner quiz", "**/api/assessment/quizzes", "legend" },
        { "runner abort", "**/api/planning/sessions/*/abort", "#runner-heading" },
        { "result", "**/api/planning/sessions/*/result", "#runner-heading" },
    };

    [Theory]
    [MemberData(nameof(Retries))]
    public async Task Retry_KeepsTheFocus_AndLeadsToTheContent(string name, string request, string content)
    {
        var fails = true;
        TaskCompletionSource? held = null;
        var (path, prepare) = name switch
        {
            "summary" or "source" or "passage" => (Summary, (Func<IPage, Task>)AnswerSourcesAsync),
            "question" => (Quiz, browser => Material.AnswerQuizAsync(browser)),
            "cards" => (LearnCardsPageTests.Path, browser => LearnCardsPageTests.AnswerCardsAsync(browser)),
            "runner quiz" => ($"/lernen/{Material.ReviewBlockId}", AnswerSessionAsync),
            _ => (Runner, AnswerSessionAsync),
        };
        await using var open = await shell.OpenSignedInAsync(path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await prepare(browser);
            await browser.RouteAsync(request, async route =>
            {
                if (held is not null)
                {
                    await held.Task;
                }

                await (fails ? route.AbortAsync() : route.FallbackAsync());
            });
        });
        var page = open.Page;
        if (name == "passage")
        {
            await page.Locator(".source-toggle").First.PressAsync("Enter");
        }
        else if (name == "runner checks")
        {
            await SeeAsync(page, ".summary-text p");
            await page.Locator(".unit-actions button").PressAsync("Enter");
        }
        else if (name is "runner abort" or "result")
        {
            await AskAbortAsync(page);
            await page.Locator(".runner-abort-confirm").PressAsync("Enter");
        }

        var retry = page.Locator(name == "source" ? ".summary-sources li:first-child .state-actions button" : "main .state-actions button");
        await Assertions.Expect(retry).ToHaveTextAsync("Erneut versuchen");

        held = new TaskCompletionSource();
        await retry.PressAsync("Enter");
        await Assertions.Expect(retry).ToHaveTextAsync("Wird geladen …");
        await Assertions.Expect(retry).ToBeFocusedAsync();
        held.SetResult();
        await Assertions.Expect(retry).ToHaveTextAsync("Erneut versuchen");
        await Assertions.Expect(retry).ToBeFocusedAsync();

        fails = false;
        await retry.PressAsync("Enter");
        await Assertions.Expect(page.Locator(content).First).ToBeFocusedAsync();
        await Assertions.Expect(retry).ToHaveCountAsync(0);
    }

    // The retry button goes away while the user is somewhere else.
    [Fact]
    public async Task AbortQuestion_KeepsTheFocus_WhenARetryGetsThrough()
    {
        var fails = true;
        var held = new TaskCompletionSource();
        await using var open = await shell.OpenSignedInAsync(Runner, WebShell.PhoneWidth, prepare: async browser =>
        {
            await AnswerSessionAsync(browser);
            await browser.RouteAsync("**/api/content/topics/*/summaries/*", async route =>
            {
                if (fails)
                {
                    await route.AbortAsync();
                    return;
                }

                await held.Task;
                await route.FallbackAsync();
            });
        });
        var page = open.Page;
        var retry = page.Locator("main .state-actions button");
        await Assertions.Expect(retry).ToHaveTextAsync("Erneut versuchen");
        fails = false;
        await retry.PressAsync("Enter");
        await Assertions.Expect(retry).ToHaveTextAsync("Wird geladen …");

        await page.Locator(".runner-abort-button").PressAsync("Enter");
        await Assertions.Expect(page.Locator("#runner-confirm-heading")).ToBeFocusedAsync();
        held.SetResult();
        await SeeAsync(page, ".summary-text p");
        await Assertions.Expect(retry).ToHaveCountAsync(0);
        await page.WaitForTimeoutAsync(300);

        await Assertions.Expect(page.Locator("#runner-confirm-heading")).ToBeFocusedAsync();
    }

    // Two sources fail together and the page renders again, the error is read once.
    [Fact]
    public async Task FailedSource_IsAnnouncedOnce()
    {
        await using var open = await shell.OpenSignedInAsync(Summary, WebShell.PhoneWidth, prepare: async browser =>
        {
            await browser.AddInitScriptAsync("""
                window.announced = 0;
                new MutationObserver(records => {
                    for (const record of records) {
                        const target = record.target.nodeType === 1 ? record.target : record.target.parentElement;
                        if (target?.closest(".source [role=status]") && (record.type === "characterData" || record.addedNodes.length > 0)) {
                            window.announced += target.closest("[role=status]").innerText.includes("Quelle") ? 1 : 0;
                        }
                    }
                }).observe(document, { subtree: true, childList: true, characterData: true });
                """);
            await AnswerSourcesAsync(browser);
            await browser.RouteAsync("**/api/content/documents", route => route.AbortAsync());
        });
        var page = open.Page;
        await Assertions.Expect(page.Locator(".source .notice")).ToHaveCountAsync(2);
        Assert.Equal(1, await page.Locator(".source [role=status] .notice").CountAsync());
        var announced = await page.EvaluateAsync<int>("() => window.announced");
        Assert.True(announced > 0);

        await page.Locator(".summary-length[aria-pressed=true]").PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);

        Assert.Equal(announced, await page.EvaluateAsync<int>("() => window.announced"));
        await AxeScan.AssertNoViolationsAsync(page, "a summary whose sources failed");
    }

    private static Task SeeAsync(IPage page, string selector) => Assertions.Expect(page.Locator(selector).First).ToBeVisibleAsync();

    private static async Task ToQuestionAsync(IPage page)
    {
        await SeeAsync(page, ".summary-text p");
        await page.Locator(".unit-actions button").PressAsync("Enter");
        await SeeAsync(page, "legend");
    }

    private static async Task AnswerAsync(IPage page, int option)
    {
        await page.Locator($"#option-{option}").CheckAsync();
        await page.Locator("main form button[type=submit]").PressAsync("Enter");
        await SeeAsync(page, "#feedback-heading");
    }

    private static async Task AskAbortAsync(IPage page)
    {
        await SeeAsync(page, ".summary-text p");
        await page.Locator(".runner-abort-button").PressAsync("Enter");
        await SeeAsync(page, ".runner-confirm");
    }

    private static async Task AnswerSessionAsync(IPage browser)
    {
        await Material.AnswerPlanAsync(browser, Material.Plan());
        await Material.AnswerSessionAsync(browser, [], []);
    }

    // A summary with a code block and two sources, the first opens at its passage.
    private static async Task AnswerSourcesAsync(IPage browser)
    {
        await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        await browser.RouteAsync("**/api/content/topics/*/summaries/standard", route => PlainText.FulfillAsync(route, new
        {
            topicId = Material.TopicId,
            length = "standard",
            status = "ready",
            text = Text.ReplaceLineEndings("\n"),
            failureCode = (string?)null,
            aiGenerated = true,
            createdAt = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc),
            sources = new[] { Source(Material.DocumentId, SectionId), Source(Guid.NewGuid(), null) },
        }));
        await browser.RouteAsync("**/api/content/sections/*/original", route => PlainText.FulfillAsync(route, new
        {
            documentId = Material.DocumentId,
            sectionId = SectionId,
            title = "Skript Biologie",
            format = (string?)null,
            hasFile = false,
            text = "Davor steht etwas. Die binäre Suche halbiert. Danach geht es weiter.",
            start = 19,
            length = 26,
            truncatedBefore = true,
            truncatedAfter = false,
            position = 1,
        }));
    }

    private static object Source(Guid documentId, Guid? sectionId) => new
    {
        documentId,
        documentTitle = "Skript Biologie",
        sectionId,
        pageFrom = (int?)null,
        pageTo = (int?)null,
    };
}