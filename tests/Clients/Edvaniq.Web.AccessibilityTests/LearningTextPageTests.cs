using System.Text.Json;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #1419: the texts of the AI from a phone to a desktop, with everything a text can hold
public sealed class LearningTextPageTests(WebShell shell)
{
    private const int Narrow = 320;
    private const string Directory = "/themen/verzeichnis";

    internal static readonly string Path = $"/themen/{Material.TopicId}/lerntext";

    private static readonly Guid First = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid Second = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");

    private const string Text = """
        Licht spaltet **Wasser**, dabei entsteht Sauerstoff.

        ## Ausbeute

        Der Anteil ist $\frac{a_1 + a_2 + a_3 + a_4 + a_5 + a_6 + a_7 + a_8 + a_9}{b_1 + b_2 + b_3 + b_4 + b_5 + b_6 + b_7 + b_8 + b_9}$.

        ```python
        def ausbeute(licht, wasser):
            return min(licht, wasser) * 2  # eine lange Zeile, die auf keinem Handy in die Breite passt
        ```

        - Thylakoid
        - Stroma
        """;

    [Theory]
    [InlineData(Narrow)]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task LongTexts_Fit(int width)
    {
        await using var page = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerAsync(browser));

        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Lerntext zu „Photosynthese“");
        await Assertions.Expect(page.Page.Locator(".lesson-part h2")).ToHaveTextAsync(["Lichtreaktion", Material.LongWord]);
        await Assertions.Expect(page.Page.Locator(".lesson-text[data-ai-generated=true]")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Page.Locator(".lesson-text math").First).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".lesson-note .ai-note").First).ToContainTextAsync("KI kann Fehler machen.");
        await ReflowTests.AssertFitsAsync(page.Page, $"{Path} at {width} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} at {width} px");
        await ReflowTests.AssertTabWalkAsync(page.Page, $"{Path} at {width} px");
    }

    [Fact]
    public async Task FromTheDirectory_ByKeyboard()
    {
        await using var page = await shell.OpenSignedInAsync(Directory, Narrow, prepare: browser => AnswerAsync(browser));
        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Photosynthese", Exact = true }).PressAsync("Enter");

        var link = page.Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Lerntext lesen zu „Photosynthese“" });
        await Assertions.Expect(link).ToBeVisibleAsync();
        await ReflowTests.AssertFitsAsync(page.Page, $"{Directory} with the way to the text");
        await link.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + Path);
        await Assertions.Expect(page.Page.Locator(".lesson-text").First).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData("Uploaded", ".lesson-waits")]
    [InlineData("Failed", ".lesson-failed")]
    public async Task WithoutTheText_ThePageSaysWhy(string status, string notice)
    {
        await using var page = await shell.OpenSignedInAsync(Path, Narrow, prepare: browser => AnswerAsync(browser, status));

        await Assertions.Expect(page.Page.Locator($".lesson-status[role=status] {notice}")).ToHaveCountAsync(1);
        await ReflowTests.AssertFitsAsync(page.Page, $"{Path} {status}");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"{Path} {status}");
    }

    internal static async Task AnswerAsync(IPage page, string status = "Ready")
    {
        await TopicDirectoryPageTests.AnswerAsync(page);
        await page.RouteAsync("**/api/content/documents", route => FulfillAsync(route, new[]
        {
            new
            {
                id = Material.DocumentId,
                title = "Photosynthese",
                status,
                failureReason = status == "Failed" ? "Die KI hat keinen brauchbaren Text geliefert." : null,
                createdAt = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc),
                learningGoalId = Material.GoalId,
                origin = "synthetic",
            },
        }));
        await page.RouteAsync("**/api/content/outlines?learningGoalId=*", route => FulfillAsync(route, new { title = "Nicht gefunden" }, 404));
        await page.RouteAsync("**/api/knowledge/topics/*/sections", route =>
        {
            // each subtopic has a section with its own id, the topic itself has none
            var topic = Guid.Parse(new Uri(route.Request.Url).Segments[^2].TrimEnd('/'));
            return FulfillAsync(route, topic == Material.TopicId ? [] : new[] { new { documentId = Material.DocumentId, sectionId = topic } });
        });
        await page.RouteAsync("**/api/content/sections/*/original", route =>
        {
            var section = Guid.Parse(new Uri(route.Request.Url).Segments[^2].TrimEnd('/'));
            var text = $"# {(section == First ? "Lichtreaktion" : "Name")}\n\n{(section == Second ? $"{Material.LongWord}.\n\n" : "")}{Text.ReplaceLineEndings("\n")}";
            return status != "Ready"
                ? FulfillAsync(route, new { title = "Nicht gefunden" }, 404)
                : FulfillAsync(route, new
                {
                    documentId = Material.DocumentId,
                    sectionId = section,
                    title = "Photosynthese",
                    format = "text",
                    hasFile = false,
                    text,
                    start = 0,
                    length = text.Length,
                    position = section == First ? 0 : 1,
                    aiGenerated = true,
                });
        });
    }

    private static Task FulfillAsync(IRoute route, object body, int status = 200) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });
}