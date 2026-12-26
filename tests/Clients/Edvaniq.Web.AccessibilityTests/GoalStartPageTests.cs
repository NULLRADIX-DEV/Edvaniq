using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #558: from a new goal to its first session by keyboard alone, on a narrow phone and on a desktop
public sealed class GoalStartPageTests(WebShell shell)
{
    private static readonly string Path = $"/lernziele/{Material.GoalId}/start";

    [Theory]
    [InlineData(320)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task KeyboardAlone_LeadsToTheFirstSession(int width)
    {
        var backend = new Backend();
        await using var open = await shell.OpenSignedInAsync(Path, width, prepare: browser => AnswerAsync(browser, backend));
        var page = open.Page;
        var keys = page.Keyboard;
        var step = page.Locator(".goal-start-step");
        await Assertions.Expect(step).ToHaveTextAsync("Als Nächstes: Material hinzufügen");
        await CheckAsync(page, $"the material step at {width} px");

        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Überspringen", Exact = true }).FocusAsync();
        await keys.PressAsync("Tab");
        await keys.PressAsync("Tab");
        await Assertions.Expect(page.Locator("#paste-text")).ToBeFocusedAsync();
        await keys.TypeAsync("Die Photosynthese wandelt Licht in Zucker um.");
        await Material.Confirmation(page).FocusAsync();
        await keys.PressAsync("Space");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Themen erkennen" }).PressAsync("Enter");

        await Assertions.Expect(step).ToHaveTextAsync("Deine erste Session entsteht gerade.");
        await CheckAsync(page, $"the analysis at {width} px");

        backend.Phase = Phase.Questions;
        await Assertions.Expect(step).ToHaveTextAsync("Als Nächstes: Themen einschätzen");
        await CheckAsync(page, $"the rating step at {width} px");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Themen einschätzen", Exact = true }).PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/einschaetzung\\?von=start$"));
        await page.Locator("a.assessment-skip").First.PressAsync("Enter");

        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + Path + "?einschaetzung=1");
        await Assertions.Expect(step).ToHaveTextAsync("Deine erste Session entsteht gerade.");
        await Assertions.Expect(page.Locator(".goal-start-more")).ToContainTextAsync("Themen einschätzen");

        backend.Phase = Phase.Test;
        await Assertions.Expect(step).ToHaveTextAsync("Als Nächstes: Kurztest machen");
        await CheckAsync(page, $"the short test step at {width} px");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Kurztest machen", Exact = true }).PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("/kurztest\\?von=start$"));
        await page.Locator("a[href$='start?kurztest=1']").First.PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + Path + "?kurztest=1");

        backend.Phase = Phase.Ready;
        await Assertions.Expect(step).ToHaveTextAsync("Deine erste Session ist bereit.");
        await CheckAsync(page, $"the session step at {width} px");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Jetzt lernen", Exact = true }).PressAsync("Enter");

        await Assertions.Expect(page).ToHaveURLAsync($"{shell.Address}/lernen/{Material.BlockId}");
    }

    internal static async Task AnswerAsync(IPage page, Backend backend)
    {
        await Material.AnswerGoalAsync(page, []);
        await page.RouteAsync("**/api/content/documents", route =>
        {
            if (route.Request.Method == "POST")
            {
                backend.Phase = Phase.Topics;
                return FulfillAsync(route, Document(backend.Phase));
            }

            return FulfillAsync(route, backend.Phase == Phase.Empty ? [] : new[] { Document(backend.Phase) });
        });
        await page.RouteAsync("**/api/knowledge/topics", route =>
            FulfillAsync(route, backend.Phase >= Phase.Questions ? Material.Topics : []));
        await page.RouteAsync("**/api/learningengine/self-assessments**", route => FulfillAsync(route, new
        {
            topics = backend.Phase >= Phase.Questions ? new object[] { new { topicId = Material.TopicId, rating = (int?)null, locked = false } } : [],
        }));
        await page.RouteAsync("**/api/assessment/quizzes/placement?**", route => FulfillAsync(route, new
        {
            learningGoalId = Material.GoalId,
            status = backend.Phase >= Phase.Test ? "available" : "unavailable",
            questions = Array.Empty<object>(),
        }));
        await page.RouteAsync("**/api/planning/plan/today", route => FulfillAsync(route, Plan(ready: backend.Phase == Phase.Ready)));
    }

    private static object Document(Phase phase) => new
    {
        id = Material.DocumentId,
        title = "Skript Biologie",
        status = phase >= Phase.Test ? "Ready" : "Analyzing",
        step = phase switch { Phase.Topics => "topics", Phase.Questions => "questions", _ => null },
        createdAt = DateTime.UtcNow,
        learningGoalId = Material.GoalId,
    };

    private static object Plan(bool ready) => new
    {
        studyDay = new DateOnly(2026, 12, 26),
        blocks = ready
            ? new object[] { new { id = Material.BlockId, topicId = Material.TopicId, minutes = 15, kind = "learn", done = false, learningGoalId = Material.GoalId } }
            : [],
        dailyGoal = ready ? "open" : "none",
        nextBlockId = ready ? Material.BlockId : (Guid?)null,
        emptyReason = ready ? null : "noTopics",
        masteryAvailable = true,
        shortenedTopicIds = Array.Empty<Guid>(),
        questionPoolsAvailable = true,
        notReadyTopicIds = Array.Empty<Guid>(),
        learningGoals = new[] { new { id = Material.GoalId, name = "Biologie-Klausur" } },
    };

    private static async Task CheckAsync(IPage page, string state)
    {
        await ReflowTests.AssertFitsAsync(page, state);
        await AxeScan.AssertNoViolationsAsync(page, state);
    }

    private static Task FulfillAsync(IRoute route, object body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });

    internal enum Phase
    {
        Empty,
        Topics,
        Questions,
        Test,
        Ready,
    }

    // What the services have by now, the test moves it on
    internal sealed class Backend
    {
        private volatile Phase phase;

        public Phase Phase
        {
            get => phase;
            set => phase = value;
        }
    }
}