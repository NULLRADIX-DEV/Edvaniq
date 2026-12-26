using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// Cards on request with the keyboard only, the button keeps the focus in every state
public sealed class CardRequestPageTests(WebShell shell)
{
    // WCAG 2.5.5 asks for 44 CSS pixels
    private const float SmallestTarget = 44;

    private const string Quota = "Dein Tageskontingent ist aufgebraucht. Morgen geht es weiter.";

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task AtTheTopic_FromTheButtonToTheNewCards(int width)
    {
        var content = new Content { Round = Pending };
        await using var open = await shell.OpenSignedInAsync("/themen/verzeichnis", width, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await content.AnswerAsync(browser);
        });
        var page = open.Page;
        await page.Locator(".disclosure", new PageLocatorOptions { HasTextString = "Photosynthese" }).PressAsync("Enter");
        var button = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Karten erstellen zu „Photosynthese“" });
        await AssertLargeEnoughAsync(button);

        await button.PressAsync("Enter");

        var request = page.Locator(".card-request").First;
        await Assertions.Expect(request.Locator("[role=status]")).ToContainTextAsync("Karten werden erstellt …");
        await Assertions.Expect(request.Locator("button")).ToBeFocusedAsync();
        await CheckAsync(page, "cards being written", width);

        content.Finish(5);

        await Assertions.Expect(request.Locator("[role=status]")).ToContainTextAsync("5 neue Karten sind da.");
        await Assertions.Expect(request.Locator("button")).ToBeFocusedAsync();
        await CheckAsync(page, "new cards at the topic", width);
        Assert.Equal(1, content.Requests);
    }

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task WithoutAnyCard_TheListMakesSome_AndOpensThem(int width)
    {
        var content = new Content { Counted = 0, Round = Pending };
        await using var open = await shell.OpenSignedInAsync("/karten", width, prepare: async browser =>
        {
            await CardListPageTests.AnswerAsync(browser);
            await content.AnswerAsync(browser);
        });
        var page = open.Page;
        await Assertions.Expect(page.Locator(".card-list-status")).ToContainTextAsync("Du hast noch keine Karten.");
        await page.GetByLabel("Thema", new PageGetByLabelOptions { Exact = true }).SelectOptionAsync(Material.TopicId.ToString());
        var button = page.Locator(".card-request-button");
        await AssertLargeEnoughAsync(button);
        await CheckAsync(page, "no cards", width);

        await button.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".card-request [role=status]")).ToContainTextAsync("Karten werden erstellt …");
        content.Finish(3);

        var topic = page.Locator(".card-group-heading button").First;
        await Assertions.Expect(topic).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(topic).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".card-front")).ToHaveCountAsync(2);
        await CheckAsync(page, "the first cards", width);
    }

    [Fact]
    public async Task TopicWithoutCards_GoesOnWithARound()
    {
        var content = new Content { Counted = 0, Round = Pending };
        await using var open = await shell.OpenSignedInAsync($"/themen/{Material.TopicId}/karten/lernen", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
            await browser.RouteAsync("**/api/flashcards/cards/today*", route => FulfillAsync(route, new
            {
                cards = content.Counted == 0 ? [] : new[] { Card() },
                remainingDue = 0,
                newCardLimitReached = false,
                masteryAvailable = true,
            }));
            await content.AnswerAsync(browser);
        });
        var button = open.Page.Locator(".cards-done .card-request-button");
        await AssertLargeEnoughAsync(button);
        await CheckAsync(open.Page, "a topic without cards", WebShell.PhoneWidth);

        await button.PressAsync("Enter");
        content.Finish(1);

        await Assertions.Expect(open.Page.Locator(".card-reveal")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task UsedUpQuota_SaysSo_AndKeepsTheFocus()
    {
        var content = new Content();
        await using var open = await shell.OpenSignedInAsync($"/karten?thema={Material.TopicId}", WebShell.PhoneWidth, prepare: async browser =>
        {
            await CardListPageTests.AnswerAsync(browser);
            await content.AnswerAsync(browser);
            await browser.RouteAsync("**/api/content/topics/*/cards", route => route.Request.Method != "POST" ? route.FallbackAsync() : route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 429,
                ContentType = "application/problem+json",
                Body = JsonSerializer.Serialize(new { title = Quota, status = 429 }, JsonSerializerOptions.Web),
            }));
        });
        var request = open.Page.Locator(".card-request").First;

        await request.Locator("button").PressAsync("Enter");

        await Assertions.Expect(request.Locator("[role=status]")).ToContainTextAsync(Quota);
        await Assertions.Expect(request.Locator("button")).ToBeFocusedAsync();
        await CheckAsync(open.Page, "a used up quota", WebShell.PhoneWidth);
    }

    private static object Pending => new { topicId = Material.TopicId, status = "pending", requestedAt = DateTime.UtcNow };

    // Content and the counts of Flashcards, the cards arrive together with the finished round
    private sealed class Content
    {
        public int Counted { get; set; } = 3;

        // What the worker is at once somebody asked
        public object? Round { get; set; }

        public int Requests { get; private set; }

        public void Finish(int cards)
        {
            Counted += cards;
            Round = new { topicId = Material.TopicId, status = "ready", newCards = cards, requestedAt = DateTime.UtcNow, readyAt = DateTime.UtcNow };
        }

        public async Task AnswerAsync(IPage page)
        {
            await page.RouteAsync("**/api/content/topics/*/cards", route =>
            {
                if (route.Request.Method == "POST")
                {
                    Requests++;
                    return FulfillAsync(route, Pending, 202);
                }

                return Requests == 0 ? route.FulfillAsync(new RouteFulfillOptions { Status = 404 }) : FulfillAsync(route, Round!);
            });
            await page.RouteAsync("**/api/flashcards/cards/counts", route => FulfillAsync(route, new
            {
                topics = Counted == 0 ? [] : new[] { new { topicId = Material.TopicId, cards = Counted, suspended = 0, mistakes = 0 } },
            }));
        }
    }

    private static object Card() => new
    {
        id = Guid.NewGuid(),
        topicId = Material.TopicId,
        front = "Was entsteht bei der Photosynthese?",
        back = "Zucker und Sauerstoff",
        pairId = (Guid?)null,
        dueOn = "2026-12-24",
        nextReviewNumber = 1,
        suspended = false,
        origin = "generated",
        textChanged = false,
    };

    private static Task FulfillAsync(IRoute route, object body, int status = 200) => route.FulfillAsync(new RouteFulfillOptions
    {
        Status = status,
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
        Assert.True(box.Width >= SmallestTarget && box.Height >= SmallestTarget, $"{box.Width} x {box.Height} px is too small.");
    }
}