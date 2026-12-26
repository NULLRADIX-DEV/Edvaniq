using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #434: from the topic to a card and its place in the original, on a small phone with the keyboard only
public sealed class CardListPageTests(WebShell shell)
{
    private const int SmallestPhone = 320;

    // WCAG 2.5.5 asks for 44 CSS pixels
    private const float SmallestTarget = 44;

    private static readonly Guid Section = Guid.Parse("9d0e1f2a-3b4c-4d5e-8f6a-7b8c9d0e1f2a");

    private static readonly string Target = $"/karten?thema={Material.TopicId}";

    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task FromTheTopic_ToTheAnswerAndItsPage(int width)
    {
        await using var open = await shell.OpenSignedInAsync("/themen/verzeichnis", width, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await AnswerAsync(browser);
        });
        var page = open.Page;
        await page.Locator(".disclosure", new PageLocatorOptions { HasTextString = "Photosynthese" }).PressAsync("Enter");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Karten ansehen zu „Photosynthese“" }).PressAsync("Enter");

        var topic = page.Locator(".card-group-heading button").First;
        await Assertions.Expect(topic).ToBeFocusedAsync();
        await Assertions.Expect(topic).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + "/karten");
        await Assertions.Expect(page.Locator(".card-front")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".card-list-status")).ToBeEmptyAsync();
        await CheckAsync(page, "the cards of a topic", width);
        await AssertLargeEnoughAsync(topic);

        await page.Keyboard.PressAsync("Tab");
        var card = page.Locator(".card-front button").First;
        await Assertions.Expect(card).ToBeFocusedAsync();
        await AssertLargeEnoughAsync(card);
        await Assertions.Expect(page.Locator(".card-answer")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Locator(".card-answer")).ToContainTextAsync("In den Thylakoiden");
        await Assertions.Expect(page.Locator(".source-line")).ToContainTextAsync("Skript Biologie, S. 3");
        await CheckAsync(page, "an open card", width);
        await AxeScan.AssertHeadingOrderAsync(page, "an open card");
        await page.Locator(".source-toggle").PressAsync("Enter");
        await Assertions.Expect(page.Locator("a[href*='#page=3']")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task NextPage_TakesTheFocusToItsFirstCard()
    {
        await using var open = await shell.OpenSignedInAsync(Target, SmallestPhone, prepare: AnswerAsync);
        var page = open.Page;
        var more = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Weitere Karten laden" });
        await AssertLargeEnoughAsync(more);

        await more.PressAsync("Enter");

        await Assertions.Expect(page.Locator(".card-front")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator(".card-front button").Nth(2)).ToBeFocusedAsync();
        await Assertions.Expect(more).ToHaveCountAsync(0);
        await CheckAsync(page, "all cards of a topic", SmallestPhone);
    }

    [Fact]
    public async Task ReportedCard_LeavesANoteWithTheFocus()
    {
        var sent = new List<string>();
        await using var open = await shell.OpenSignedInAsync(Target, SmallestPhone, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync("**/api/flashcards/cards/*/flag", route =>
            {
                sent.Add(route.Request.PostData ?? "");
                return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
            });
        });
        var page = open.Page;
        await page.Locator(".card-front button").First.PressAsync("Enter");
        var report = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Karte melden" });
        await AssertLargeEnoughAsync(report);
        await report.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".report-heading")).ToBeFocusedAsync();
        await CheckAsync(page, "the reasons at a card", SmallestPhone);

        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");

        var note = page.Locator(".card-gone span");
        await Assertions.Expect(note).ToHaveTextAsync("Du hast diese Karte gemeldet.");
        await Assertions.Expect(note).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".card-front")).ToHaveCountAsync(1);
        await CheckAsync(page, "a reported card", SmallestPhone);
        Assert.Equal(["""{"reason":"wrong"}"""], sent);
    }

    [Fact]
    public async Task Filters_ComeBackAfterAReload()
    {
        await using var open = await shell.OpenSignedInAsync("/karten", SmallestPhone, prepare: AnswerAsync);
        var page = open.Page;
        await page.GetByLabel("Lernziel").SelectOptionAsync(Material.GoalId.ToString());
        await page.GetByLabel("Herkunft").SelectOptionAsync("Aus Fragen gespeichert");
        await Assertions.Expect(page.Locator(".card-group")).ToHaveCountAsync(1);

        await page.ReloadAsync();

        await Assertions.Expect(page.GetByLabel("Lernziel")).ToHaveValueAsync(Material.GoalId.ToString());
        await Assertions.Expect(page.GetByLabel("Herkunft")).ToHaveValueAsync("fragen");
        await Assertions.Expect(page.Locator(".card-group")).ToHaveCountAsync(1);
        await CheckAsync(page, "the filtered list", SmallestPhone);
    }

    [Fact]
    public async Task WithoutCardsAndTopics_ThePageLeadsToTheTopics()
    {
        await using var open = await shell.OpenSignedInAsync("/karten", SmallestPhone, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync("**/api/flashcards/cards/counts", route => FulfillAsync(route, new { topics = Array.Empty<object>() }));
            await browser.RouteAsync("**/api/knowledge/topics?includeHidden=true", route => FulfillAsync(route, Array.Empty<object>()));
        });

        await Assertions.Expect(open.Page.Locator(".card-list-status")).ToContainTextAsync("Du hast noch keine Karten.");
        await Assertions.Expect(open.Page.Locator(".state-actions a")).ToHaveTextAsync("Zu den Themen");
        await CheckAsync(open.Page, "no cards", SmallestPhone);
    }

    // #1318: cards of a completed goal, shown and hidden again by keyboard alone
    [Theory]
    [InlineData(SmallestPhone, false)]
    [InlineData(SmallestPhone, true)]
    [InlineData(WebShell.PhoneWidth, true)]
    [InlineData(WebShell.DesktopWidth, false)]
    [InlineData(WebShell.DesktopWidth, true)]
    public async Task CompletedGoal_IsShownAndHiddenAgain(int width, bool largeText)
    {
        await using var open = await shell.OpenSignedInAsync("/karten", width, prepare: AnswerWithCompletedGoalAsync);
        var page = open.Page;
        if (largeText)
        {
            await page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        }

        var state = largeText ? " with large text" : "";
        var toggle = page.GetByRole(AriaRole.Switch, new PageGetByRoleOptions { Name = "Karten beendeter Lernziele anzeigen", Exact = true });
        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.Locator(".card-group")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".card-list-status")).ToContainTextAsync("Du kannst sie oben einblenden.");
        await AssertLargeEnoughAsync(page.Locator(".switch-field label"));
        await CheckAsync(page, "hidden cards" + state, width);

        await toggle.PressAsync("Space");

        await Assertions.Expect(toggle).ToBeCheckedAsync();
        await Assertions.Expect(toggle).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".card-group")).ToHaveCountAsync(2);
        await CheckAsync(page, "the cards of a completed goal" + state, width);
        await page.ReloadAsync();
        await Assertions.Expect(toggle).ToBeCheckedAsync();

        await toggle.PressAsync("Space");

        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        await Assertions.Expect(toggle).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".card-group")).ToHaveCountAsync(0);
    }

    // The tick alone has to tell on from off, the system's own colors leave nothing else
    [Fact]
    public async Task CompletedGoalSwitch_LooksDifferentWhenOn_InForcedColors()
    {
        await using var open = await shell.OpenSignedInAsync("/karten", SmallestPhone, prepare: AnswerWithCompletedGoalAsync);
        var page = open.Page;
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });
        var toggle = page.Locator("#cards-completed");
        await toggle.PressAsync("Space");
        await Assertions.Expect(toggle).ToBeCheckedAsync();
        await CheckAsync(page, "the switch in forced colors", SmallestPhone);
        var on = await toggle.ScreenshotAsync();

        await toggle.PressAsync("Space");

        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        Assert.NotEqual(on, await toggle.ScreenshotAsync());
    }

    // #435: from the topic to a card of one's own, the text stays when its answer got lost
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task NewCard_IsWrittenFromItsTopic(int width)
    {
        var lost = true;
        await using var open = await shell.OpenSignedInAsync(Target, width, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync(url => new Uri(url).AbsolutePath == "/api/flashcards/cards", route =>
                route.Request.Method != "POST" ? route.FallbackAsync()
                : lost ? route.AbortAsync()
                : route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 201,
                    ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new { cards = new[] { Card("Frage", "Antwort", "own") } }, JsonSerializerOptions.Web),
                }));
        });
        var page = open.Page;
        var link = page.Locator(".card-group-panel .new-card-link").First;
        await AssertLargeEnoughAsync(link);
        await link.PressAsync("Enter");

        await Assertions.Expect(page.Locator("#new-card-topic")).ToHaveValueAsync(Material.TopicId.ToString());
        await CheckAsync(page, "a new card", width);
        await AssertLargeEnoughAsync(page.Locator(".new-card-both"));
        await page.Locator("#new-card-front").FillAsync("Was ist " + Material.LongWord + "?");
        await page.Locator("#new-card-back").FillAsync("Ein langes Wort");
        var save = page.Locator(".new-card [type=submit]");
        await AssertLargeEnoughAsync(save);
        await save.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".new-card-unsure")).ToContainTextAsync("Wir wissen nicht, ob die Karte angelegt wurde.");
        await Assertions.Expect(page.Locator("#new-card-back")).ToHaveValueAsync("Ein langes Wort");
        await CheckAsync(page, "a new card without an answer", width);

        lost = false;
        await save.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".new-card-saved")).ToContainTextAsync("Die Karte ist gespeichert.");
        await Assertions.Expect(page.Locator("#new-card-front")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#new-card-front")).ToHaveValueAsync("");
        await CheckAsync(page, "a saved new card", width);
    }

    // #1403: the names a screen reader lists, with both cards open
    [Fact]
    public async Task ButtonsOfOpenCards_NameTheirQuestion()
    {
        await using var open = await shell.OpenSignedInAsync(Target, SmallestPhone, prepare: AnswerAsync);
        var page = open.Page;
        await page.Locator(".card-front button").Nth(0).PressAsync("Enter");
        await page.Locator(".card-front button").Nth(1).PressAsync("Enter");

        foreach (var question in new[] { "Wo läuft die Lichtreaktion ab, etwa bei …", "Was entsteht dabei?" })
        {
            foreach (var action in new[] { "Karte melden", "Karte bearbeiten", "Karte aussetzen", "Karte löschen" })
            {
                await Assertions.Expect(page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = $"{action}: {question}", Exact = true })).ToHaveCountAsync(1);
            }
        }

        await CheckAsync(page, "two open cards", SmallestPhone);
    }

    // #435: every step keeps the focus where the user goes on
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task OpenCard_IsEditedSuspendedAndDeleted(int width)
    {
        var card = JsonSerializer.SerializeToNode(Card("Was ist ATP?", "Ein Energieträger", "generated"), JsonSerializerOptions.Web)!;
        await using var open = await shell.OpenSignedInAsync(Target, width, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync(url => new Uri(url).AbsolutePath == "/api/flashcards/cards", route => FulfillAsync(route, new { cards = new[] { card }, nextCursor = (string?)null }));
            await browser.RouteAsync($"**/api/flashcards/cards/{card["id"]}/suspended", route =>
            {
                card["suspended"] = route.Request.Method == "PUT";
                return FulfillAsync(route, card);
            });
            await browser.RouteAsync($"**/api/flashcards/cards/{card["id"]}", route =>
            {
                if (route.Request.Method == "DELETE")
                {
                    return route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
                }

                card["front"] = JsonNode.Parse(route.Request.PostData!)!["front"]!.GetValue<string>();
                card["textChanged"] = true;
                return FulfillAsync(route, card);
            });
        });
        var page = open.Page;
        var front = page.Locator(".card-front button");
        await front.PressAsync("Enter");
        foreach (var button in await page.Locator(".card-action").AllAsync())
        {
            await AssertLargeEnoughAsync(button);
        }

        await page.Locator(".card-edit").PressAsync("Enter");
        var field = page.Locator("textarea").First;
        await Assertions.Expect(field).ToBeFocusedAsync();
        await CheckAsync(page, "a card being edited", width);
        await field.FillAsync("Was leistet ATP?");
        await page.Locator(".card-edit-ways [type=submit]").PressAsync("Enter");
        await Assertions.Expect(front).ToContainTextAsync("Was leistet ATP?");
        await Assertions.Expect(front).ToBeFocusedAsync();

        var suspend = page.Locator(".card-suspend");
        await suspend.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-facts")).ToContainTextAsync("Ausgesetzt");
        await Assertions.Expect(suspend).ToBeFocusedAsync();
        await CheckAsync(page, "a suspended card", width);

        await page.Locator(".card-delete-open").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-delete-heading")).ToBeFocusedAsync();
        await CheckAsync(page, "the question before deleting", width);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Locator(".card-delete-open")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-delete-heading")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-gone span")).ToHaveTextAsync("Karte gelöscht.");
        await Assertions.Expect(page.Locator(".card-gone span")).ToBeFocusedAsync();
        await CheckAsync(page, "a deleted card", width);
    }

    // #1218: the group above the topics, from the first card to an empty group, with the keyboard only
    [Theory]
    [InlineData(SmallestPhone)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task CardsWithoutTopic_GetOneByOneAndAllAtOnce(int width)
    {
        var loose = new List<object> { Card("Was ist " + Material.LongWord + "?", "Ein langes Wort", "own"), Card("Zwei?", "Zwei", "own"), Card("Drei?", "Drei", "own") };
        await using var open = await shell.OpenSignedInAsync("/karten", width, prepare: async browser =>
        {
            await AnswerAsync(browser);
            await browser.RouteAsync("**/api/flashcards/cards/without-topic", route => FulfillAsync(route, new { count = loose.Count, cards = loose }));
            await browser.RouteAsync("**/api/flashcards/cards/without-topic/topic", route =>
            {
                var assigned = loose.Count;
                loose.Clear();
                return FulfillAsync(route, new { assigned });
            });
            await browser.RouteAsync(url => Guid.TryParse(new Uri(url).Segments[^1], out _) && url.Contains("/flashcards/cards/", StringComparison.Ordinal), route =>
            {
                var moved = loose[0];
                loose.RemoveAt(0);
                return FulfillAsync(route, moved);
            });
        });
        var page = open.Page;
        var toggle = page.Locator(".loose-cards-heading button");
        await AssertLargeEnoughAsync(toggle);
        await toggle.PressAsync("Enter");
        await page.Locator(".loose-cards .card-front button").First.PressAsync("Enter");
        await CheckAsync(page, "cards without a topic", width);
        await AxeScan.AssertHeadingOrderAsync(page, "cards without a topic");

        var one = page.Locator(".card-panel .assign-topic");
        await AssertLargeEnoughAsync(one.Locator("button"));
        await one.Locator("button").PressAsync("Enter");
        await Assertions.Expect(one.Locator("select")).ToBeFocusedAsync();
        await CheckAsync(page, "no topic chosen", width);
        await one.Locator("select").SelectOptionAsync(Material.TopicId.ToString());
        await one.Locator("button").PressAsync("Enter");

        var done = page.Locator(".loose-cards-done p");
        await Assertions.Expect(done).ToBeFocusedAsync();
        await Assertions.Expect(done).ToContainTextAsync("1 Karte gehört jetzt zu");
        await Assertions.Expect(page.Locator(".loose-cards .card-front")).ToHaveCountAsync(2);

        var all = page.Locator(".loose-cards .assign-topic").First;
        await all.Locator("select").SelectOptionAsync(Material.TopicId.ToString());
        await all.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Alle 2 Karten zuordnen" }).PressAsync("Enter");

        await Assertions.Expect(done).ToContainTextAsync("2 Karten gehören jetzt zu");
        await Assertions.Expect(done).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".loose-cards")).ToHaveCountAsync(0);
        await CheckAsync(page, "all cards have a topic", width);
    }

    // Two pages at the topic, the first card has a long word and a place in a PDF
    internal static async Task AnswerAsync(IPage page)
    {
        await Material.AnswerAsync(page, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
        await Material.AnswerGoalListAsync(page, Material.Goals);
        await page.RouteAsync("**/api/content/documents/*/sections", route => FulfillAsync(route, new[]
        {
            new { sectionId = Section, position = 0, pageFrom = 3, pageTo = 3 },
        }));
        await page.RouteAsync("**/api/content/sections/*/original", route => FulfillAsync(route, new
        {
            documentId = Material.DocumentId,
            sectionId = Section,
            title = "Skript Biologie",
            format = "pdf",
            hasFile = true,
            page = 3,
            pageTo = 3,
            truncatedBefore = false,
            truncatedAfter = false,
            position = 0,
        }));
        await page.RouteAsync("**/api/flashcards/cards/counts", route => FulfillAsync(route, new
        {
            topics = new[]
            {
                new { topicId = Material.TopicId, cards = 3, suspended = 1, mistakes = 1 },
                new { topicId = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d"), cards = 1, suspended = 0, mistakes = 0 },
            },
        }));
        await page.RouteAsync("**/api/flashcards/cards/without-topic", route => FulfillAsync(route, new { count = 0, cards = Array.Empty<object>() }));
        await page.RouteAsync(url => new Uri(url).AbsolutePath == "/api/flashcards/cards", route => FulfillAsync(
            route,
            route.Request.Url.Contains("cursor=", StringComparison.Ordinal)
                ? new { cards = new[] { Card("Was ist ATP?", "Ein Energieträger", "own", suspended: true) }, nextCursor = (string?)null }
                : new
                {
                    cards = new[]
                    {
                        Card("Wo läuft die **Lichtreaktion** ab, etwa bei " + Material.LongWord + "?", "In den Thylakoiden", "generated"),
                        Card("Was entsteht dabei?", "Sauerstoff\nATP", "mistake"),
                    },
                    nextCursor = (string?)"weiter",
                }));
    }

    internal static async Task AnswerWithCompletedGoalAsync(IPage page)
    {
        await AnswerAsync(page);
        var completed = JsonSerializer.SerializeToNode(Material.Goals[0])!.AsObject();
        completed["status"] = "completed";
        await Material.AnswerGoalListAsync(page, [completed, Material.Goals[1]]);
    }

    private static object Card(string front, string back, string origin, bool suspended = false) => new
    {
        id = Guid.NewGuid(),
        topicId = Material.TopicId,
        front,
        back,
        pairId = (Guid?)null,
        dueOn = "2026-12-24",
        nextReviewNumber = 1,
        suspended,
        explanation = origin == "own" ? null : "Dort sitzt das `Chlorophyll`.",
        source = origin == "own" ? null : new { documentId = Material.DocumentId, sectionId = Section, model = "m", promptVersion = "p" },
        origin,
        textChanged = false,
    };

    private static Task FulfillAsync(IRoute route, object body) => route.FulfillAsync(new RouteFulfillOptions
    {
        ContentType = "application/json",
        Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
    });

    private static async Task CheckAsync(IPage page, string state, int width)
    {
        await ReflowTests.AssertFitsAsync(page, $"{state} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page, $"{state} at {width} px");
    }

    private static async Task AssertLargeEnoughAsync(ILocator target)
    {
        var box = await target.BoundingBoxAsync();
        Assert.NotNull(box);
        Assert.True(box.Height >= SmallestTarget, $"The target is {box.Height} px high.");
    }
}