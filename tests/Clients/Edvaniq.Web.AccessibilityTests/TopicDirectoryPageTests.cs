using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #294: the topic directory on a phone. Topics open with the keyboard and show their key terms and sources, hidden ones
// sit apart, nothing scrolls sideways, and each state passes axe-core.
public sealed class TopicDirectoryPageTests(WebShell shell)
{
    private const string Path = "/themen/verzeichnis";
    private const string Mastery = "**/api/learningengine/mastery";
    private const float SmallestTarget = 44;
    private const int SmallestPhone = 320;

    private static readonly Guid Subtopic = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    private static readonly Guid HiddenId = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");

    private static readonly Guid OtherHiddenId = Guid.Parse("9d4e5f6a-7b8c-4d9e-8f0a-2b3c4d5e6f7a");

    private static readonly Guid Section = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d");

    [Fact]
    public async Task TopicsOpen_ByKeyboard_OnAPhone_WithTermsAndSources()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: AnswerAsync);
        var topic = Toggle(page.Page, "Photosynthese");
        await Assertions.Expect(topic).ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(page.Page.Locator(".directory-ai-hint")).ToContainTextAsync("Von der KI vorgeschlagen");
        await AssertLargeEnoughAsync(topic);
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} closed at {WebShell.PhoneWidth} px");

        await topic.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(topic).ToHaveAttributeAsync("aria-expanded", "true");
        var panel = page.Page.Locator($"#{await topic.GetAttributeAsync("aria-controls")}");
        await Assertions.Expect(panel.Locator("dt").First).ToHaveTextAsync("Chlorophyll");
        await Assertions.Expect(panel.Locator(".topic-sources").First).ToHaveTextAsync("Skript Biologie: S. 3–4");

        var subtopic = Toggle(page.Page, "Lichtreaktion");
        await subtopic.FocusAsync();
        await page.Page.Keyboard.PressAsync("Space");
        await Assertions.Expect(subtopic).ToHaveAttributeAsync("aria-expanded", "true");

        var hidden = page.Page.Locator(".directory-hidden > h2 button");
        await hidden.ClickAsync();
        await Assertions.Expect(page.Page.Locator("#hidden-topics")).ToContainTextAsync("Zellatmung");

        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} open at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task OpenTopic_LeadsToPractice_ByKeyboard_OnASmallPhone()
    {
        await using var page = await shell.OpenSignedInAsync(Path, SmallestPhone, prepare: AnswerAsync);
        var topic = Toggle(page.Page, "Photosynthese");
        await topic.FocusAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        var panel = page.Page.Locator($"#{await topic.GetAttributeAsync("aria-controls")}");
        await Assertions.Expect(panel.Locator("dt").First).ToHaveTextAsync("Chlorophyll");

        var links = panel.Locator(":scope > .topic-links a");
        foreach (var link in await links.AllAsync())
        {
            await AssertLargeEnoughAsync(link);
        }

        await ReflowTests.AssertFitsAsync(page.Page, $"an open topic at {SmallestPhone} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, $"{Path} with an open topic");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with an open topic at {SmallestPhone} px");

        await page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Üben zu „Photosynthese“" }).PressAsync("Enter");
        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/themen/{Material.TopicId}/ueben");
    }

    // #1403: the names a screen reader lists, with a topic and its subtopic open
    [Fact]
    public async Task ToolsOfOpenTopics_NameTheirTopic()
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: AnswerAsync);
        await Toggle(page.Page, "Photosynthese").PressAsync("Enter");
        await Toggle(page.Page, "Lichtreaktion").PressAsync("Enter");

        foreach (var name in new[]
        {
            "Umbenennen: Photosynthese", "Unterthema hinzufügen: Photosynthese", "Ausblenden: Photosynthese", "Umbenennen: Lichtreaktion", "Ausblenden: Lichtreaktion",
        })
        {
            await Assertions.Expect(Toggle(page.Page, name)).ToHaveCountAsync(1);
        }

        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with open tools at {WebShell.PhoneWidth} px");
    }

    // #295: rename, hide with undo and add on a phone with the keyboard only. The focus follows each step, and each state
    // passes axe-core.
    [Fact]
    public async Task TopicsChange_ByKeyboard_OnAPhone()
    {
        var changes = new List<string>();
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await AnswerChangesAsync(browser, changes);
        });
        var keys = page.Page.Keyboard;
        var topic = Toggle(page.Page, "Photosynthese");
        await topic.FocusAsync();
        await keys.PressAsync("Enter");
        var panel = page.Page.Locator($"#{await topic.GetAttributeAsync("aria-controls")}");
        await Assertions.Expect(panel.Locator("dt").First).ToHaveTextAsync("Chlorophyll");

        var rename = panel.Locator(":scope > .topic-tools button", new LocatorLocatorOptions { HasText = "Umbenennen" });
        await AssertLargeEnoughAsync(rename);
        await rename.FocusAsync();
        await keys.PressAsync("Enter");
        var field = page.Page.Locator($"#rename-{Material.TopicId:N}");
        await Assertions.Expect(field).ToBeFocusedAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} renaming at {WebShell.PhoneWidth} px");
        await keys.PressAsync("Control+A");
        await keys.TypeAsync("Fotosynthese");
        await keys.PressAsync("Enter");

        var status = page.Page.Locator(".directory-edit-status");
        await Assertions.Expect(status).ToContainTextAsync("Das Thema heißt jetzt „Fotosynthese“.");
        await Assertions.Expect(rename).ToBeFocusedAsync();

        await keys.PressAsync("Tab");
        await keys.PressAsync("Tab");
        await Assertions.Expect(panel.Locator(":scope > .topic-tools .topic-hide")).ToBeFocusedAsync();
        await keys.PressAsync("Enter");

        await Assertions.Expect(status).ToContainTextAsync("„Photosynthese“ ist samt 2 Unterthemen ausgeblendet.");
        var undo = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Rückgängig" });
        await Assertions.Expect(undo).ToBeFocusedAsync();
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} hidden at {WebShell.PhoneWidth} px");
        await keys.PressAsync("Enter");
        await Assertions.Expect(status).ToContainTextAsync("„Photosynthese“ ist wieder eingeblendet.");

        await page.Page.Locator("#topic-add-toggle").PressAsync("Enter");
        await page.Page.Locator("#topic-add-name").FocusAsync();
        await keys.TypeAsync("Zellteilung");
        await keys.PressAsync("Enter");
        await Assertions.Expect(status).ToContainTextAsync("„Zellteilung“ ist hinzugefügt.");

        Assert.Equal(
            [
                $"PATCH /api/knowledge/topics/{Material.TopicId}",
                $"PUT /api/knowledge/topics/{Material.TopicId}/hidden",
                $"DELETE /api/knowledge/topics/{Material.TopicId}/hidden",
                "POST /api/knowledge/topics",
            ],
            changes);
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} added at {WebShell.PhoneWidth} px");
    }

    // #470: with others still hidden and as the last one
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HiddenTopic_ComesBack_ByKeyboard_OnAPhone(bool othersStayHidden)
    {
        var shown = false;
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            AnswerShowAsync(browser, HiddenId, () => shown = true, () =>
            [
                .. Material.Topics,
                Topic(HiddenId, "Zellatmung", hidden: !shown),
                .. othersStayHidden ? [Topic(OtherHiddenId, "Zellteilung", hidden: true)] : Array.Empty<object>(),
            ]));

        await ShowByKeyboardAsync(page.Page, "Zellatmung");

        await Assertions.Expect(page.Page.Locator(".directory-edit-status[role=status]")).ToContainTextAsync("„Zellatmung“ ist wieder eingeblendet.");
        await Assertions.Expect(page.Page.Locator(".directory-list > li > .topic-entry > h2")).ToHaveTextAsync(["Photosynthese", "Zellatmung"]);
        var topic = Toggle(page.Page, "Zellatmung");
        await Assertions.Expect(topic).ToBeFocusedAsync();
        var hidden = page.Page.Locator(".directory-hidden > h2 button");
        if (othersStayHidden)
        {
            await Assertions.Expect(hidden).ToHaveTextAsync("Ausgeblendete Themen (1)");
            await Assertions.Expect(hidden).ToHaveAttributeAsync("aria-expanded", "true");
        }
        else
        {
            await Assertions.Expect(hidden).ToHaveCountAsync(0);
        }

        await Assertions.Expect(topic).ToHaveAccessibleDescriptionAsync("85 %, sicher");
        await Assertions.Expect(topic).ToBeFocusedAsync();
        await Assertions.Expect(page.Page.Locator(".standings-status")).ToBeEmptyAsync();
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} shown again at {WebShell.PhoneWidth} px");
    }

    // #470: a subtopic has no button while its topic is closed
    [Fact]
    public async Task HiddenSubtopic_ComesBack_AndTheFocusGoesToItsClosedTopic()
    {
        var shown = false;
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            AnswerShowAsync(browser, HiddenId, () => shown = true, () =>
            [
                Topic(Material.TopicId, "Photosynthese", hidden: false, Topic(HiddenId, "Dunkelreaktion", hidden: !shown)),
            ]));

        await ShowByKeyboardAsync(page.Page, "Dunkelreaktion");

        await Assertions.Expect(page.Page.Locator(".directory-edit-status[role=status]")).ToContainTextAsync("„Dunkelreaktion“ ist wieder eingeblendet.");
        await Assertions.Expect(Toggle(page.Page, "Photosynthese")).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(Toggle(page.Page, "Dunkelreaktion")).ToHaveAccessibleDescriptionAsync("85 %, sicher");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} subtopic shown again at {WebShell.PhoneWidth} px");
    }

    // #468: the state is text, at 320 px, with large text and in forced colors
    [Fact]
    public async Task Standing_IsReadWithTheTopic_AndSeenInForcedColors()
    {
        await using var page = await shell.OpenSignedInAsync(Path, 320, prepare: AnswerAsync);
        var topic = Toggle(page.Page, "Photosynthese");
        await Assertions.Expect(topic).ToHaveAccessibleDescriptionAsync("62 %, im Aufbau");
        await topic.PressAsync("Enter");
        await Assertions.Expect(Toggle(page.Page, "Lichtreaktion")).ToHaveAccessibleDescriptionAsync("70 %, Schwäche");
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with the standing at 320 px");

        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        await AssertNoSidewaysScrollAsync(page.Page);

        var bar = page.Page.Locator(".topic-standing-bar").First;
        var fill = bar.Locator("rect");
        var width = await bar.EvaluateAsync<double>("e => e.clientWidth");
        Assert.Equal(0.62, await fill.EvaluateAsync<double>("e => e.getBoundingClientRect().width") / width, 0.02);

        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });
        Assert.NotEqual(
            await bar.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor"),
            await fill.EvaluateAsync<string>("e => getComputedStyle(e).fill"));
    }

    // #468: only LearningEngine is down
    [Fact]
    public async Task WithoutLearningEngine_TheTopicsStay_AndTheFocusToo()
    {
        var fails = true;
        var held = new TaskCompletionSource();
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync(Mastery, async route =>
            {
                await held.Task;
                await (fails ? route.AbortAsync() : route.FallbackAsync());
            });
        });
        var topic = Toggle(page.Page, "Photosynthese");
        await topic.FocusAsync();
        held.SetResult();

        var status = page.Page.Locator(".standings-status");
        await Assertions.Expect(status).ToContainTextAsync("Dein Lernstand ließ sich gerade nicht laden.");
        await Assertions.Expect(topic).ToBeFocusedAsync();
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} without the standing at {WebShell.PhoneWidth} px");

        fails = false;
        await page.Page.Locator("main .state-actions button").PressAsync("Enter");
        await Assertions.Expect(topic).ToHaveAccessibleDescriptionAsync("62 %, im Aufbau");
        await Assertions.Expect(status).ToBeEmptyAsync();
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
    }

    [Theory]
    [InlineData("Analyzing", "Die Analyse läuft noch.")]
    [InlineData("Failed", "Schau beim Material nach, woran es liegt.")]
    [InlineData("Ready", "Aus deinem Material sind noch keine Themen entstanden.")]
    [InlineData(null, "Du hast noch kein Material.")]
    public async Task EmptyStates_OnAPhone_HaveNoViolations(string? status, string says)
    {
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser =>
            Material.AnswerAsync(
                browser,
                documents: [status is null ? Array.Empty<object>() : new[] { Material.Document(status) }],
                topics: [Array.Empty<object>()]));

        await Assertions.Expect(page.Page.Locator(".directory-status")).ToContainTextAsync(says);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} empty ({status ?? "no material"}) at {WebShell.PhoneWidth} px");
    }

    [Fact]
    public async Task AllHidden_OpensThem_ByKeyboard_OnASmallPhone()
    {
        await using var page = await shell.OpenSignedInAsync(Path, 320, prepare: browser =>
            Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [new[] { Topic(HiddenId, "Zellatmung", hidden: true) }]));
        await Assertions.Expect(page.Page.Locator(".directory-status")).ToContainTextAsync("Alle Themen sind ausgeblendet.");
        var show = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Ausgeblendete Themen zeigen" });
        await AssertLargeEnoughAsync(show);
        await AssertNoSidewaysScrollAsync(page.Page);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} with all topics hidden at 320 px");

        await show.PressAsync("Enter");

        var hidden = page.Page.Locator(".directory-hidden > h2 button");
        await Assertions.Expect(hidden).ToBeFocusedAsync();
        await Assertions.Expect(hidden).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(Toggle(page.Page, "Zellatmung")).ToBeVisibleAsync();
    }

    private static ILocator Toggle(IPage page, string name) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });

    private static object Topic(Guid id, string name, bool hidden, params object[] subtopics) =>
        new { id, learningGoalId = Guid.Empty, name, documentId = (Guid?)null, position = 3, hidden, subtopics };

    private static async Task ShowByKeyboardAsync(IPage page, string name)
    {
        await page.Locator(".directory-hidden > h2 button").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(Toggle(page, name)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        var show = page.Locator("#hidden-topics .topic-show");
        await AssertLargeEnoughAsync(show);
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(show).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
    }

    // LearningEngine names the topic only from the second call after it came back
    private static async Task AnswerShowAsync(IPage page, Guid id, Action show, Func<object[]> topics)
    {
        await AnswerAsync(page);
        var (shown, calls) = (false, 0);
        await page.RouteAsync("**/api/knowledge/topics?includeHidden=true", route => FulfillAsync(route, topics()));
        await page.RouteAsync($"**/api/knowledge/topics/{id}/hidden", route =>
        {
            Assert.Equal("DELETE", route.Request.Method);
            show();
            shown = true;
            return FulfillAsync(route, new { id, learningGoalId = Guid.Empty, name = "", position = 3, hidden = false });
        });
        await page.RouteAsync(Mastery, route => FulfillAsync(route, new
        {
            ruleVersion = 2,
            topics = shown && ++calls > 1
                ? new[] { new { topicId = id, mastery = 85, state = "secure", lastAnswerId = (Guid?)Material.AttemptId } }
                : [],
        }));
    }

    // The visible topics of Material plus a hidden one, a key term, and one section on pages 3 to 4 of the document.
    internal static async Task AnswerAsync(IPage page)
    {
        object[] topics =
        [
            .. Material.Topics,
            new { id = Guid.NewGuid(), learningGoalId = Guid.Empty, name = "Zellatmung", documentId = (Guid?)null, position = 3, hidden = true, subtopics = Array.Empty<object>() },
        ];
        await Material.AnswerAsync(page, documents: [new[] { Material.Document("Ready") }], topics: [topics]);
        await page.RouteAsync("**/api/knowledge/topics?includeHidden=true", route => FulfillAsync(route, topics));
        await page.RouteAsync(Mastery, route => FulfillAsync(route, new
        {
            ruleVersion = 2,
            topics = new[]
            {
                new { topicId = Material.TopicId, mastery = 62, state = "building", lastAnswerId = (Guid?)Material.AttemptId },
                new { topicId = Subtopic, mastery = 70, state = "weakness", lastAnswerId = (Guid?)Material.AttemptId },
            },
        }));
        await page.RouteAsync("**/api/knowledge/topics/*/terms", route => FulfillAsync(route, new[]
        {
            new { term = "Chlorophyll", definition = "Grüner Farbstoff, der Licht aufnimmt.", documentId = Material.DocumentId, sectionId = Section },
        }));
        await page.RouteAsync("**/api/knowledge/topics/*/sections", route => FulfillAsync(route, new[]
        {
            new { documentId = Material.DocumentId, sectionId = Section },
        }));
        await page.RouteAsync("**/api/content/documents/*/sections", route => FulfillAsync(route, new[]
        {
            new { sectionId = Section, position = 0, pageFrom = 3, pageTo = 4 },
        }));
    }

    // Knowledge takes every change and answers with the topic. The list stays as it was, only the page's messages count.
    private static async Task AnswerChangesAsync(IPage page, List<string> changes)
    {
        async Task ChangeAsync(IRoute route)
        {
            var request = route.Request;
            if (request.Method == "GET")
            {
                await route.FallbackAsync();
                return;
            }

            lock (changes)
            {
                changes.Add($"{request.Method} {new Uri(request.Url).AbsolutePath}");
            }

            var name = "Photosynthese";
            if (request.PostData is { Length: > 0 } body)
            {
                using var sent = JsonDocument.Parse(body);
                name = sent.RootElement.GetProperty("name").GetString()!;
            }

            await FulfillAsync(
                route,
                new { id = request.Method == "POST" ? Guid.NewGuid() : Material.TopicId, learningGoalId = Guid.Empty, name, position = 0, hidden = request.Method == "PUT" },
                request.Method == "POST" ? 201 : 200);
        }

        await page.RouteAsync("**/api/knowledge/topics", ChangeAsync);
        await page.RouteAsync($"**/api/knowledge/topics/{Material.TopicId}", ChangeAsync);
        await page.RouteAsync($"**/api/knowledge/topics/{Material.TopicId}/hidden", ChangeAsync);
    }

    private static Task FulfillAsync(IRoute route, object body, int status = 200) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget, $"The target is {box.Height} px high.");
        Assert.True(box.Width >= SmallestTarget, $"The target is {box.Width} px wide.");
    }

    private static async Task AssertNoSidewaysScrollAsync(IPage page)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        // text can run out of a box that fits
        var outside = await page.EvaluateAsync<string[]>("""
            () => {
                const texts = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
                const found = [];
                while (texts.nextNode()) {
                    const range = document.createRange();
                    range.selectNodeContents(texts.currentNode);
                    const right = Math.round(range.getBoundingClientRect().right);
                    if (right > document.documentElement.clientWidth && !texts.currentNode.parentElement.closest(".visually-hidden")) {
                        found.push(`${texts.currentNode.parentElement.tagName.toLowerCase()} to ${right} px: ${texts.currentNode.data.trim()}`);
                    }
                }
                return found;
            }
            """);
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways, too wide: {string.Join(" | ", outside)}.");
    }
}