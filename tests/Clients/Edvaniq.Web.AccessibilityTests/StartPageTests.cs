using System.Text.Json;

using Edvaniq.Testing;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #494: what a visitor without an account gets on "/"
public sealed class StartPageTests(WebShell shell)
{
    private const string Heading = "Lernen mit deinem eigenen Material";
    private const int Narrow = 320;

    // Every heading the main part shows while the page loads, "-" while there is none.
    private const string RecordHeadings = """
        window.headings = [];
        const look = () => {
            const main = document.querySelector("main");
            if (main) {
                const heading = main.querySelector("h1")?.textContent ?? "-";
                if (window.headings.at(-1) !== heading) window.headings.push(heading);
            }
        };
        new MutationObserver(look).observe(document, { childList: true, subtree: true, characterData: true });
        """;

    [Theory]
    [InlineData(WebShell.PhoneWidth)]
    [InlineData(WebShell.DesktopWidth)]
    public async Task Visitor_SeesBenefitAndAccess(int width)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", width);

        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync(Heading);
        await Assertions.Expect(page.Page).ToHaveTitleAsync($"{Heading} – Edvaniq");
        await Assertions.Expect(page.Page.Locator(".start-steps li")).ToHaveCountAsync(4);
        await Assertions.Expect(page.Page.GetByText("brauchst du einen Einladungscode")).ToBeVisibleAsync();
        foreach (var link in await page.Page.Locator(".start-access a").AllAsync())
        {
            var box = await link.BoundingBoxAsync();
            Assert.True(box is { Height: >= 44, Width: >= 44 }, $"A target is {box!.Width} x {box.Height} px.");
        }

        Assert.Empty(page.PolicyViolations);
        await ReflowTests.AssertFitsAsync(page.Page, $"the start page at {width} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the start page at {width} px");
    }

    [Fact]
    public async Task LargeText_FitsTheNarrowestScreen()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", Narrow);
        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");

        await ReflowTests.AssertFitsAsync(page.Page, $"the start page at {Narrow} px with large text");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the start page at {Narrow} px with large text");
    }

    public static TheoryData<int, int> Screens => new() { { 1920, 1000 }, { WebShell.DesktopWidth, 720 }, { WebShell.PhoneWidth, 812 } };

    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Visitor_SeesItAllOnOneScreen(int width, int height)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", width);

        await AssertOneScreenAsync(page.Page, height, "the start page");
    }

    // Three blocks, an exam, due cards and a weakness, the way an ordinary day looks
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_ShowsTheDayOnOneScreen(int width, int height)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day());
            await browser.RouteAsync("**/api/flashcards/cards/today", route =>
                route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = JsonSerializer.Serialize(DueCardsPageTests.Today(12, 28), JsonSerializerOptions.Web) }));
            await DueCardsPageTests.AnswerWeaknessAsync(browser);
        });
        await Assertions.Expect(page.Page.Locator(".plan-block")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Page.Locator(".due-cards-link")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".numbers-toggle")).ToBeVisibleAsync();

        await AssertOneScreenAsync(page.Page, height, "Home");
    }

    // #529: reason and goal share the line below the topic
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_WithSeveralGoals_StillFitsOnOneScreen(int width, int height)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day(severalGoals: true));
            await DueCardsPageTests.AnswerWeaknessAsync(browser);
        });
        await Assertions.Expect(page.Page.Locator(".block-reason")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Page.Locator(".block-goal")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Page.Locator(".numbers-time")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".weakness-link")).ToHaveCountAsync(1);

        await AssertOneScreenAsync(page.Page, height, "Home with several goals");
    }

    // #567: nothing learned yet, the hint takes more room than the study time
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_OnTheFirstDay_FitsOnOneScreen(int width, int height)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day());
            await HomeNumbersPageTests.AnswerAsync(browser, HomeNumbersPageTests.NothingYet());
        });
        await Assertions.Expect(page.Page.Locator(".numbers-empty")).ToBeVisibleAsync();

        await AssertOneScreenAsync(page.Page, height, "Home on the first day");
    }

    // #567: the longest times and more than one weakness, both need the most room
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_WithLongTimesAndTwoWeaknesses_StillFitsOnOneScreen(int width, int height)
    {
        await using var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day());
            await HomeNumbersPageTests.AnswerAsync(browser, HomeNumbersPageTests.Numbers(todaySeconds: 11 * 3600 + 3540, weekSeconds: 12 * 3600 + 600));
            await AnswerTwoWeaknessesAsync(browser);
        });
        await Assertions.Expect(page.Page.Locator(".numbers-time [aria-hidden]")).ToHaveTextAsync("Lernzeit: heute 11 Std. 59 Min., Woche 12 Std. 10 Min.");
        await Assertions.Expect(page.Page.Locator(".weakness-more")).ToHaveCountAsync(1);

        await AssertOneScreenAsync(page.Page, height, "Home with long times and two weaknesses");
    }

    // #515: the ordinary day with a goal that doesn't fit in before its exam
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_WithAnOverbookedGoal_StillFitsOnOneScreen(int width, int height)
    {
        await using var page = await OpenOverbookedAsync(width);

        await AssertOneScreenAsync(page.Page, height, "Home with an overbooked goal");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"Home with an overbooked goal at {width} px");
    }

    // #567: two weaknesses made the section higher, now they wait below the numbers
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_WithAnOverbookedGoalAndTwoWeaknesses_StillFitsOnOneScreen(int width, int height)
    {
        await using var page = await OpenOverbookedAsync(width, AnswerTwoWeaknessesAsync);
        await Assertions.Expect(page.Page.Locator(".weakness-more")).ToHaveCountAsync(1);

        await AssertOneScreenAsync(page.Page, height, "Home with an overbooked goal and two weaknesses");
    }

    [Fact]
    public async Task Home_WithAnOverbookedGoal_LeadsToTheStudyTime_OnTheNarrowestScreen()
    {
        await using var page = await OpenOverbookedAsync(Narrow);
        await ReflowTests.AssertFitsAsync(page.Page, $"Home with an overbooked goal at {Narrow} px");
        var way = page.Page.Locator(".overbooked-line a");
        var box = await way.BoundingBoxAsync();
        Assert.True(box is { Height: >= 44, Width: >= 44 }, $"The way on is {box!.Width} x {box.Height} px.");

        await way.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync($"{shell.Address}/einstellungen");
    }

    // #466: the plan says once what is missing
    [Theory]
    [MemberData(nameof(Screens))]
    public async Task Home_WithoutCards_StillFitsOnOneScreen(int width, int height)
    {
        await using var page = await OpenWithoutCardsAsync(width);

        await AssertOneScreenAsync(page.Page, height, "Home without cards");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"Home without cards at {width} px");
    }

    [Fact]
    public async Task Home_WithoutCards_FitsTheNarrowestScreen()
    {
        await using var page = await OpenWithoutCardsAsync(Narrow);

        await ReflowTests.AssertFitsAsync(page.Page, $"Home without cards at {Narrow} px");
    }

    // #495: Enter opens, Space closes, the links wait until the answer is open.
    [Fact]
    public async Task Faq_OpensByKeyboard_OnTheNarrowestScreen()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", Narrow);
        var questions = page.Page.Locator(".start-faq summary");
        await Assertions.Expect(questions).ToHaveCountAsync(4);
        await Assertions.Expect(page.Page.Locator(".start-faq details[open]")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Page.Locator(".start-faq a").First).ToBeHiddenAsync();

        await page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Häufige Fragen" }).PressAsync("Enter");
        await questions.First.FocusAsync();
        for (var i = 0; i < 4; i++)
        {
            var question = questions.Nth(i);
            await TabToAsync(page.Page, question);
            var box = await question.BoundingBoxAsync();
            Assert.True(box is { Height: >= 44, Width: >= 44 }, $"A question is {box!.Width} x {box.Height} px.");
            await page.Page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(page.Page.Locator(".start-faq details").Nth(i).Locator("p").First).ToBeVisibleAsync();
            await Assertions.Expect(question).ToBeFocusedAsync();
        }

        await ReflowTests.AssertFitsAsync(page.Page, $"the open questions at {Narrow} px");
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the open questions at {Narrow} px");
        await ReducedMotionTests.AssertStandsStillAsync(page.Page, "the open questions", Narrow);

        await page.Page.Keyboard.PressAsync("Space");
        await Assertions.Expect(page.Page.Locator(".start-faq details[open]")).ToHaveCountAsync(3);

        await page.Page.SetViewportSizeAsync(WebShell.DesktopWidth, 800);
        await AxeScan.AssertNoViolationsAsync(page.Page, $"the open questions at {WebShell.DesktopWidth} px");
        await page.Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '200%'; }");
        await ReflowTests.AssertFitsAsync(page.Page, $"the open questions at {WebShell.DesktopWidth} px with large text");
        await page.Page.SetViewportSizeAsync(WebShell.PhoneWidth, 800);
        await ReflowTests.AssertFitsAsync(page.Page, $"the open questions at {WebShell.PhoneWidth} px with large text");

        await page.Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Page.Locator(".start-faq")).ToBeHiddenAsync();
        await Assertions.Expect(page.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Häufige Fragen" })).ToBeFocusedAsync();
    }

    [Fact]
    public async Task Faq_OpensWithoutScript()
    {
        var page = await shell.OpenWithoutScriptAsync("/", WebShell.PhoneWidth);
        await using var context = page.Context;

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Häufige Fragen" }).ClickAsync();
        await page.Locator(".start-faq summary").Nth(1).ClickAsync();
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Zum Datenschutzhinweis" }).ClickAsync();

        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + "/datenschutz");
    }

    [Fact]
    public async Task ForcedColors_KeepTheShapeOfBothButtons()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await page.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });

        foreach (var link in await page.Page.Locator(".start-access a").AllAsync())
        {
            Assert.True(await link.EvaluateAsync<bool>(
                """
                element => {
                    const style = getComputedStyle(element);
                    return parseFloat(style.borderTopWidth) >= 2 && style.borderTopColor !== style.backgroundColor;
                }
                """));
        }

        await AxeScan.AssertNoViolationsAsync(page.Page, "the start page in forced colors");
    }

    [Theory]
    [InlineData("Registrieren", "/registrieren")]
    [InlineData("Anmelden", "/login")]
    public async Task Keyboard_LeadsIn(string link, string path)
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        var target = page.Page.Locator(".start-access").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = link });

        await TabToAsync(page.Page, target);
        await page.Page.Keyboard.PressAsync("Enter");

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync(link);
        await Assertions.Expect(page.Page.Locator("h1")).ToBeFocusedAsync();
    }

    [Theory]
    [InlineData("Registrieren", "/registrieren")]
    [InlineData("Anmelden", "/login")]
    public async Task WithoutScript_TheLinksLeadIn(string link, string path)
    {
        var page = await shell.OpenWithoutScriptAsync("/", WebShell.PhoneWidth);
        await using var context = page.Context;

        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(Heading);
        await Assertions.Expect(page.GetByText("brauchst du einen Einladungscode")).ToBeVisibleAsync();
        await page.Locator(".start-access").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = link }).ClickAsync();

        await Assertions.Expect(page).ToHaveURLAsync(shell.Address + path);
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(link);
    }

    [Fact]
    public async Task Visitor_SeesNoFlicker_WhileTheAppStarts()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/datenschutz", WebShell.PhoneWidth);
        await page.Page.AddInitScriptAsync(RecordHeadings);

        await page.LoadAsync(shell.Address + "/");

        Assert.Equal([Heading], await page.Page.EvaluateAsync<string[]>("() => window.headings"));
    }

    [Fact]
    public async Task SignedIn_NeverSeesTheStartPage_WhileTheAppStarts()
    {
        await using var page = await shell.OpenSignedInAsync("/", WebShell.PhoneWidth, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Plan());
            await browser.AddInitScriptAsync(RecordHeadings);
        });

        var headings = await page.Page.EvaluateAsync<string[]>("() => window.headings");
        Assert.Contains("Heute", headings);
        Assert.DoesNotContain(Heading, headings);
    }

    // The page came for nobody, but someone signed in in another tab before the app was up.
    [Fact]
    public async Task LoginInAnotherTab_WhileTheAppLoads_LeadsHome()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/datenschutz", WebShell.PhoneWidth);
        await Material.AnswerPlanAsync(page.Page, Material.Plan());
        await page.Page.RouteAsync("**/session/user", async route =>
        {
            await SignInElsewhereAsync(page.Page);
            await route.ContinueAsync();
        });

        await page.LoadAsync(shell.Address + "/");

        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Heute 45 Minuten");
        await Assertions.Expect(page.Page.Locator(".plan-blocks")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task BackAndReload_AfterTheLogin_ShowHome()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await Material.AnswerPlanAsync(page.Page, Material.Plan());
        await page.Page.Locator(".start-access a[href=login]").ClickAsync();
        await page.Page.FillAsync("#login-name", StubService.UserName);
        await page.Page.FillAsync("#login-password", StubService.Password);
        await page.Page.Locator("form button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Heute 45 Minuten");

        await page.Page.GoBackAsync();
        await page.Page.GoBackAsync();
        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/");
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Heute 45 Minuten");

        await page.Page.ReloadAsync();
        await page.WaitUntilInteractiveAsync();
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Heute 45 Minuten");
    }

    // The visitor's page lies in the history while another tab signs in.
    [Fact]
    public async Task BackToTheStartPage_AfterALoginInAnotherTab_ShowsHome()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.PhoneWidth);
        await Material.AnswerPlanAsync(page.Page, Material.Plan());
        await page.LoadAsync(shell.Address + "/datenschutz");
        await SignInElsewhereAsync(page.Page);

        await page.Page.GoBackAsync();

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/");
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Heute 45 Minuten");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/login")]
    [InlineData("/registrieren")]
    [InlineData("/datenschutz")]
    public async Task FirstTab_AfterLoading_IsTheSkipLink(string path)
    {
        await using var page = await shell.OpenAsync(shell.Address, path, WebShell.PhoneWidth);

        await page.Page.Keyboard.PressAsync("Tab");

        await Assertions.Expect(page.Page.Locator(".skip-link")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task ProtectedPage_LeadsToTheLogin_WithTheFocusOnItsHeading()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.DesktopWidth);

        await page.Page.EvaluateAsync("() => Blazor.navigateTo('themen')");

        await Assertions.Expect(page.Page).ToHaveURLAsync(shell.Address + "/login?returnUrl=%2Fthemen");
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Anmelden");
        await Assertions.Expect(page.Page.Locator("h1")).ToBeFocusedAsync();
    }

    private static Task AnswerTwoWeaknessesAsync(IPage browser) =>
        browser.RouteAsync("**/api/learningengine/mastery", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new
            {
                ruleVersion = 2,
                topics = new[]
                {
                    new { topicId = Material.TopicId, mastery = 30, state = "weakness" },
                    new { topicId = Material.LightReactionId, mastery = 40, state = "weakness" },
                },
            }, JsonSerializerOptions.Web),
        }));

    private async Task<ShellPage> OpenOverbookedAsync(int width, Func<IPage, Task>? weaknesses = null)
    {
        var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day(overbooked: new { cause = "budget", topicIds = new[] { Material.TopicId } }));
            await browser.RouteAsync("**/api/flashcards/cards/today", route =>
                route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = JsonSerializer.Serialize(DueCardsPageTests.Today(12, 28), JsonSerializerOptions.Web) }));
            await (weaknesses ?? DueCardsPageTests.AnswerWeaknessAsync)(browser);
        });
        await Assertions.Expect(page.Page.Locator(".overbooked-line span"))
            .ToHaveTextAsync("Für „Biologie-Klausur im ersten Halbjahr“ ist mehr zu lernen, als bis zur Prüfung in deine Lernzeit passt.");
        await Assertions.Expect(page.Page.Locator(".due-cards-link")).ToBeVisibleAsync();
        await Assertions.Expect(page.Page.Locator(".numbers-time")).ToBeVisibleAsync();
        return page;
    }

    private async Task<ShellPage> OpenWithoutCardsAsync(int width)
    {
        var page = await shell.OpenSignedInAsync("/", width, prepare: async browser =>
        {
            await Material.AnswerPlanAsync(browser, Material.Day(cardsAvailable: false));
            await DueCardsPageTests.FailAsync(browser);
            await DueCardsPageTests.AnswerWeaknessAsync(browser);
        });
        await Assertions.Expect(page.Page.Locator(".plan-cards")).ToHaveTextAsync("Deine fälligen Karten sind gerade nicht abrufbar. Lernen kannst du trotzdem.");
        await Assertions.Expect(page.Page.Locator(".due-cards-status")).ToContainTextAsync("Nicht geladen.");
        await Assertions.Expect(page.Page.Locator(".numbers-time")).ToBeVisibleAsync();
        return page;
    }

    // Fits with the footer, and the shell still reaches down to the edge.
    internal static async Task AssertOneScreenAsync(IPage page, int height, string where)
    {
        await page.SetViewportSizeAsync(page.ViewportSize!.Width, height);

        var below = await page.EvaluateAsync<int>("() => document.documentElement.scrollHeight - window.innerHeight");
        Assert.True(below <= 0, $"{where} scrolls {below} px at {page.ViewportSize!.Width} x {height} px.");
        await Assertions.Expect(page.Locator(".shell-footer a").Last).ToBeInViewportAsync(new LocatorAssertionsToBeInViewportOptions { Ratio = 1 });
        await ReflowTests.AssertFitsAsync(page, $"{where} at {page.ViewportSize!.Width} x {height} px");
    }

    private static async Task TabToAsync(IPage page, ILocator target)
    {
        for (var press = 0; press < 20 && !await target.EvaluateAsync<bool>("element => element === document.activeElement"); press++)
        {
            await page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(target).ToBeFocusedAsync();
    }

    private async Task SignInElsewhereAsync(IPage page)
    {
        var login = await page.Context.APIRequest.PostAsync(shell.Address + "/session/login", new APIRequestContextOptions
        {
            DataObject = new { name = StubService.UserName, password = StubService.Password },
        });
        Assert.Equal(204, login.Status);
    }
}