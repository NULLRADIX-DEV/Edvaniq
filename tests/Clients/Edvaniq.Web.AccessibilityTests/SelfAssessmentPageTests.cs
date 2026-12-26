using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #548: thirty topics rated by keyboard alone, and five steps next to each other at 320 px.
public sealed class SelfAssessmentPageTests(WebShell shell)
{
    private const int Count = 30;
    private const float SmallestTarget = 44;

    private static readonly string Path = $"/lernziele/{Material.GoalId}/einschaetzung";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task ThirtyTopics_ReadAtEveryWidth(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerAsync(browser, []));
        await Assertions.Expect(page.Page.Locator(".rating-field")).ToHaveCountAsync(Count - 1);

        var steps = page.Page.Locator(".rating-field").First.Locator(".rating-choice");
        var first = (await steps.First.BoundingBoxAsync())!;
        for (var i = 0; i < 5; i++)
        {
            var box = (await steps.Nth(i).BoundingBoxAsync())!;
            Assert.True(box.Width >= SmallestTarget && box.Height >= SmallestTarget, $"Step {i + 1} is {box.Width} x {box.Height} px.");
            Assert.Equal(first.Y, box.Y);
        }

        await ReflowTests.AssertFitsAsync(page.Page, $"{Path} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} at {width} px");
    }

    [Fact]
    public async Task KeyboardAlone_RatesOneTopicPerStop()
    {
        var sent = new List<string>();
        await using var page = await shell.OpenSignedInAsync(Path, WebShell.PhoneWidth, prepare: browser => AnswerAsync(browser, sent));
        var keys = page.Page.Keyboard;
        await page.Page.Locator("a.assessment-skip").First.FocusAsync();

        // One stop per topic: Tab goes in, the arrows choose.
        await keys.PressAsync("Tab");
        await keys.PressAsync("Space");
        await keys.PressAsync("ArrowRight");
        await keys.PressAsync("ArrowRight");
        var group = page.Page.GetByRole(AriaRole.Group, new PageGetByRoleOptions { Name = "Thema 1", Exact = true });
        await Assertions.Expect(group.GetByRole(AriaRole.Radio, new LocatorGetByRoleOptions { Name = "3, teilweise verstanden" })).ToBeFocusedAsync();
        await Assertions.Expect(group.Locator(".rating-word")).ToHaveTextAsync("3, teilweise verstanden");

        await keys.PressAsync("Tab");
        await keys.PressAsync("Space");
        await Assertions.Expect(page.Page.Locator(".rating-field").Nth(1).GetByRole(AriaRole.Radio).First).ToBeCheckedAsync();

        for (var i = 2; i < Count; i++)
        {
            await keys.PressAsync("Tab");
        }

        await Assertions.Expect(page.Page.Locator(".assessment-form button[type=submit]")).ToBeFocusedAsync();
        await keys.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/");
        using var body = JsonDocument.Parse(Assert.Single(sent));
        Assert.Equal([3, 1], body.RootElement.GetProperty("ratings").EnumerateArray().Select(rating => rating.GetProperty("rating").GetInt32()));
    }

    // Thirty topics, the last one locked.
    internal static async Task AnswerAsync(IPage page, List<string> sent)
    {
        await Material.AnswerPlanAsync(page, Material.Plan());
        await Material.AnswerGoalAsync(page, []);
        await Material.AnswerAsync(page, documents: [new[] { Material.Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/learningengine/self-assessments**", route =>
        {
            if (route.Request.Method == "PUT")
            {
                sent.Add(route.Request.PostData ?? "");
                using var body = JsonDocument.Parse(route.Request.PostData ?? "{}");
                return FulfillAsync(route, new
                {
                    topics = body.RootElement.GetProperty("ratings").EnumerateArray()
                        .Select(rating => new { topicId = rating.GetProperty("topicId").GetGuid(), rating = rating.GetProperty("rating").GetInt32(), locked = false })
                        .ToArray(),
                    unknownTopicIds = Array.Empty<Guid>(),
                });
            }

            return FulfillAsync(route, new { topics = new[] { new { topicId = Id(Count), rating = 2, locked = true } } });
        });
    }

    private static object[] Topics =>
        [.. Enumerable.Range(1, Count).Select(number => new
        {
            id = Id(number),
            learningGoalId = Material.GoalId,
            name = number == 2 ? Material.LongWord : $"Thema {number}",
            documentId = Material.DocumentId,
            position = number,
            subtopics = Array.Empty<object>(),
        })];

    private static Guid Id(int number) => new(number, 0, 0, new byte[8]);

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });
}