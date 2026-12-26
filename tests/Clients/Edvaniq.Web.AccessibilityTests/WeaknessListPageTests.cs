using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #454: the weaknesses on Home, on a phone and by keyboard
public sealed class WeaknessListPageTests(WebShell shell)
{
    private static readonly Guid Subtopic = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid LongWordTopic = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");

    private static readonly object[] Weak =
    [
        Standing(Subtopic, 30, "weakness"), Standing(LongWordTopic, 40, "weakness"), Standing(Material.TopicId, 70, "weakness"),
        Standing(Guid.Parse("9d4e5f6a-7b8c-4d9e-8f1a-2b3c4d5e6f7a"), 71, "weakness"),
    ];

    [Fact]
    public async Task Weaknesses_StandBelowLearnNow_AndReadOnAPhone()
    {
        await using var page = await OpenHomeAsync(WebShell.PhoneWidth, Weak);
        var links = page.Page.Locator(".weakness-link");
        await Assertions.Expect(links).ToHaveCountAsync(1);
        await Assertions.Expect(links.First).ToHaveAccessibleDescriptionAsync("30 %, Schwäche");
        var list = await page.Page.Locator(".weaknesses").BoundingBoxAsync();
        var button = await page.Page.Locator(".learn-now-button").BoundingBoxAsync();
        Assert.True(list!.Y > button!.Y + button.Height, "The list stands above the main button.");
        foreach (var target in await page.Page.Locator(".weaknesses a, .weaknesses button").AllAsync())
        {
            var box = await target.BoundingBoxAsync();
            Assert.True(box is { Height: >= 44, Width: >= 44 }, $"A target is {box!.Width} x {box.Height} px.");
        }

        await AssertCleanAsync(page.Page, $"{WebShell.PhoneWidth} px");

        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });
        await Assertions.Expect(page.Page.Locator(".weakness .topic-standing-text").First).ToBeVisibleAsync();
        var bar = page.Page.Locator(".weakness .topic-standing-bar").First;
        Assert.NotEqual(
            await bar.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor"),
            await bar.Locator("rect").EvaluateAsync<string>("e => getComputedStyle(e).fill"));
        await AssertCleanAsync(page.Page, "forced colors");
    }

    [Fact]
    public async Task LargeText_StaysInside_At320()
    {
        await using var page = await OpenHomeAsync(320, Weak);
        await Assertions.Expect(page.Page.Locator(".weakness-link")).ToHaveCountAsync(1);
        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");

        await AssertInsideAsync(page.Page);
        await page.Page.Locator(".weakness-more").PressAsync("Enter");
        await Assertions.Expect(page.Page.Locator(".weakness-link").Nth(1)).ToBeFocusedAsync();
        await AssertInsideAsync(page.Page);
    }

    [Fact]
    public async Task Weakness_LeadsToItsSubtopic_ByKeyboard_AndOnlyOnce()
    {
        await using var page = await OpenHomeAsync(WebShell.PhoneWidth, Weak);
        var link = page.Page.Locator(".weakness-link").First;
        await Assertions.Expect(link).ToHaveTextAsync("Lichtreaktion");
        for (var i = 0; i < 40 && !await link.EvaluateAsync<bool>("e => e === document.activeElement"); i++)
        {
            await page.Page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(link).ToBeFocusedAsync();
        await page.Page.Keyboard.PressAsync("Enter");

        var topic = page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Lichtreaktion", Exact = true });
        await Assertions.Expect(topic).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(topic).ToBeFocusedAsync();
        await Assertions.Expect(topic).ToBeInViewportAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/themen/verzeichnis");
        await AssertCleanAsync(page.Page, "the topic open");

        await page.Page.GoBackAsync();
        await Assertions.Expect(page.Page.Locator(".weakness-link")).ToHaveCountAsync(1);
        await page.Page.GoForwardAsync();
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Photosynthese", Exact = true }))
            .ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(page.Page.Locator("main h1")).ToBeFocusedAsync();
    }

    [Theory]
    [InlineData("secure", "Gerade hast du keine Schwächen. Gut gemacht!")]
    [InlineData("new", "Nach ein paar Fragen siehst du hier, was noch Übung braucht.")]
    public async Task WithoutWeaknesses_HasNoViolations(string state, string says)
    {
        await using var page = await OpenHomeAsync(WebShell.PhoneWidth, [Standing(Material.TopicId, 85, state)]);

        await Assertions.Expect(page.Page.Locator(".weaknesses-status")).ToHaveTextAsync(says);
        await AssertCleanAsync(page.Page, state);
    }

    private static object Standing(Guid topicId, int mastery, string state) => new { topicId, mastery, state, lastAnswerId = (Guid?)null };

    private async Task<ShellPage> OpenHomeAsync(int width, object[] standings)
    {
        var home = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await TopicDirectoryPageTests.AnswerAsync(browser);
            await Material.AnswerPlanAsync(browser, Material.Plan());
            object[] topics =
            [
                .. Material.Topics,
                new { id = Guid.Parse("9d4e5f6a-7b8c-4d9e-8f1a-2b3c4d5e6f7a"), learningGoalId = Guid.Empty, name = "Zellteilung", documentId = (Guid?)null, position = 3, subtopics = Array.Empty<object>() },
            ];
            await browser.RouteAsync("**/api/knowledge/topics", route => FulfillAsync(route, topics));
            await browser.RouteAsync("**/api/learningengine/mastery", route => FulfillAsync(route, new { ruleVersion = 2, topics = standings }));
        });
        await HomeNumbersPageTests.OpenNumbersAsync(home.Page);
        return home;
    }

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web) });

    private static async Task AssertCleanAsync(IPage page, string state)
    {
        await AssertInsideAsync(page);
        await AxeScan.AssertNoViolationsAsync(page, $"weaknesses, {state}");
    }

    private static async Task AssertInsideAsync(IPage page)
    {
        var overflow = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
        Assert.True(overflow <= 0, $"The page scrolls {overflow} px sideways.");
        var outside = await page.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('.weaknesses a, .weaknesses button, .weaknesses li')].filter(e => {
                const own = e.getBoundingClientRect();
                const parent = e.parentElement.getBoundingClientRect();
                return own.right > parent.right + 1 || e.scrollWidth > e.clientWidth + 1;
            }).map(e => e.textContent.trim())
            """);
        Assert.Empty(outside);
    }
}