using System.Text.Json;

using Edvaniq.Client.TestData;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// shared by the plain text tests: hostile text, topics named with it, the check that nothing ran
internal static class PlainText
{
    public static string All => string.Join(" ", HostileText.Payloads);

    // ids of Material.Topics, every name all payloads at once
    public static object[] Topics =>
    [
        new
        {
            id = Material.TopicId,
            learningGoalId = Material.GoalId,
            name = All,
            documentId = Material.DocumentId,
            position = 0,
            subtopics = new[]
            {
                new { id = Material.LightReactionId, name = All, documentId = Material.DocumentId, position = 1 },
                new { id = Material.LongWordTopicId, name = All, documentId = Material.DocumentId, position = 2 },
            },
        },
    ];

    public static async Task AssertNothingRanAsync(ShellPage page, Watch watch, string shown)
    {
        await page.Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Assert.Equal("undefined", await page.Page.EvaluateAsync<string>("() => typeof window.__xss"));
        Assert.Empty(await page.Page.Locator(shown).Locator(HostileText.Injected).EvaluateAllAsync<string[]>(
            "found => found.filter(element => !element.matches(" + OwnIcon + ")).map(element => element.outerHTML.slice(0, 200))"));
        Assert.Empty(watch.Dialogs);
        Assert.Empty(watch.Errors);
    }

    // the page's own icons, a payload svg always brings a handler
    private const string OwnIcon = "'svg[focusable=false][aria-hidden=true]:not([onload])'";

    public static Guid Id(int index) => new($"00000000-0000-4000-8000-{index:D12}");

    public static Task FulfillAsync(IRoute route, object body, int status = 200) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });

    // dialogs the page opened and errors it logged
    public sealed class Watch
    {
        private readonly List<string> dialogs = [];
        private readonly List<string> errors = [];

        public IReadOnlyList<string> Dialogs
        {
            get
            {
                lock (dialogs)
                {
                    return [.. dialogs];
                }
            }
        }

        public IReadOnlyList<string> Errors
        {
            get
            {
                lock (errors)
                {
                    return [.. errors];
                }
            }
        }

        // a load cut off by the runner's network counts for nothing
        public void Reset()
        {
            lock (dialogs)
            {
                dialogs.Clear();
            }

            lock (errors)
            {
                errors.Clear();
            }
        }

        public void On(IPage page)
        {
            page.Dialog += (_, dialog) =>
            {
                lock (dialogs)
                {
                    dialogs.Add(dialog.Message);
                }

                _ = dialog.DismissAsync();
            };
            page.Console += (_, message) =>
            {
                if (message.Type == "error")
                {
                    Add(message.Text);
                }
            };
            page.PageError += (_, error) => Add(error);
        }

        private void Add(string error)
        {
            lock (errors)
            {
                errors.Add(error);
            }
        }
    }
}