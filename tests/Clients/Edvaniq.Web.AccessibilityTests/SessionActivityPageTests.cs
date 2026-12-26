using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #399: what the browser counts as activity in a session, with a clock the test moves on
public sealed class SessionActivityPageTests(WebShell shell)
{
    // Longer than the script stays quiet after a signal
    private const int NextSignalMs = 31_000;

    // Wheel and touch, nothing else on the page listens to those on the document
    private const int ListenedTo = 2;

    private static string Path => $"/lernen/{Material.BlockId}";

    [Fact]
    public async Task UsingThePage_TellsOnce_ThenAgainAfterAWhile()
    {
        var signals = new Signals();
        await using var page = await OpenAsync(signals);

        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(1);
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Mouse.WheelAsync(0, 50);
        await signals.AssertAsync(1);

        await page.Page.Clock.FastForwardAsync(NextSignalMs);
        await signals.AssertAsync(1);
        await page.Page.Mouse.WheelAsync(0, 50);
        await signals.AssertAsync(2);

        await page.Page.Clock.FastForwardAsync(NextSignalMs);
        await page.Page.Locator("#runner-heading").ClickAsync();
        await signals.AssertAsync(3);
        Assert.All(signals.Bodies, body => Assert.True(string.IsNullOrEmpty(body), body));
    }

    // A hidden tab, or the app scrolling by itself, is nobody learning
    [Fact]
    public async Task HiddenTab_AndWhatThePageDoesItself_TellNothing()
    {
        var signals = new Signals();
        await using var page = await OpenAsync(signals);

        await page.Page.EvaluateAsync(
            """
            () => {
                document.body.style.minHeight = '5000px';
                window.scrollTo(0, 400);
                document.querySelector('#runner-heading').click();
                document.querySelector('#runner-heading').focus();
            }
            """);
        await signals.AssertAsync(0);

        await SetVisibilityAsync(page.Page, "hidden");
        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(0);

        await SetVisibilityAsync(page.Page, "visible");
        await signals.AssertAsync(0);
        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(1);
    }

    // Offline the signal is lost, back online only the next activity counts
    [Fact]
    public async Task LostSignal_IsNotSentLater_AndSaysNothing()
    {
        var signals = new Signals { Offline = true };
        await using var page = await OpenAsync(signals);

        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(1);
        signals.Offline = false;
        await page.Page.Clock.FastForwardAsync(NextSignalMs);

        await signals.AssertAsync(1);
        await Assertions.Expect(page.Page.Locator(".runner-status")).ToHaveTextAsync("");
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(2);
    }

    // The page stays loaded, so only the script itself can stop listening
    [Fact]
    public async Task AfterLeavingTheRunner_NothingIsTold()
    {
        var signals = new Signals();
        await using var page = await OpenAsync(signals);
        await page.Page.Keyboard.PressAsync("Tab");
        await signals.AssertAsync(1);
        await page.Page.EvaluateAsync("() => { window.stillTheSamePage = true; }");
        Assert.Equal(ListenedTo, await ListenersAsync(page.Page));

        await page.Page.Clock.FastForwardAsync(NextSignalMs);
        await page.Page.EvaluateAsync("() => Blazor.navigateTo('themen')");
        await Assertions.Expect(page.Page.Locator("#material-add-toggle")).ToBeVisibleAsync();
        Assert.True(await page.Page.EvaluateAsync<bool>("() => window.stillTheSamePage === true"));
        Assert.Equal(0, await ListenersAsync(page.Page));
        await page.Page.Keyboard.PressAsync("Tab");
        await page.Page.Mouse.WheelAsync(0, 50);
        await page.Page.Locator("h1").ClickAsync();

        await signals.AssertAsync(1);
    }

    private async Task<ShellPage> OpenAsync(Signals signals)
    {
        var page = await shell.OpenSignedInAsync(Path, WebShell.DesktopWidth, prepare: async browser =>
        {
            await browser.Clock.InstallAsync();
            await browser.AddInitScriptAsync(
                """
                window.activityListeners = 0;
                for (const [name, change] of [['addEventListener', 1], ['removeEventListener', -1]]) {
                    const original = document[name];
                    document[name] = function (type, ...rest) {
                        window.activityListeners += type === 'wheel' || type === 'touchmove' ? change : 0;
                        return original.call(document, type, ...rest);
                    };
                }
                """);
            await Material.AnswerAsync(browser, documents: [new[] { Material.Document("Ready") }], topics: [Material.Topics]);
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await Material.AnswerSessionAsync(browser, [], []);
            await browser.RouteAsync("**/api/planning/sessions/*/activity", signals.AnswerAsync);
        });
        await Assertions.Expect(page.Page.Locator("#runner-heading")).ToHaveTextAsync("Schritt 1 von 3: Neues Thema");
        await Assertions.Expect(page.Page.Locator(".summary-text p").First).ToBeVisibleAsync();
        await page.Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        return page;
    }

    private static Task<int> ListenersAsync(IPage page) => page.EvaluateAsync<int>("() => window.activityListeners");

    private static Task SetVisibilityAsync(IPage page, string state) => page.EvaluateAsync(
        "state => Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => state })", state);

    private sealed class Signals
    {
        private readonly List<string?> bodies = [];
        private volatile bool offline;

        public bool Offline
        {
            get => offline;
            set => offline = value;
        }

        public IReadOnlyList<string?> Bodies
        {
            get
            {
                lock (bodies)
                {
                    return [.. bodies];
                }
            }
        }

        public Task AnswerAsync(IRoute route)
        {
            lock (bodies)
            {
                bodies.Add(route.Request.PostData);
            }

            return Offline ? route.AbortAsync("internetdisconnected") : route.FulfillAsync(new() { Status = 204 });
        }

        // Waits for the signals, then a moment longer, so one too many shows as well
        public async Task AssertAsync(int expected)
        {
            for (var i = 0; i < 50 && Bodies.Count < expected; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(expected, Bodies.Count);
        }
    }
}