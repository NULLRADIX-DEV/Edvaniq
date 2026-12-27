using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #566: the calls of all parts of Home together, over the same clients the browser has
public sealed class HomeCallsTests : BunitContext
{
    private const string Topic = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";
    private const string Plan = "/api/planning/plan/today";
    private const string Topics = "/api/knowledge/topics";
    private const string Documents = "/api/content/documents";

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static readonly Dictionary<string, string> Answers = new()
    {
        [Plan] = $$"""{"studyDay":"2026-11-11","blocks":[{"topicId":"{{Topic}}","minutes":5,"kind":"learn"}],"masteryAvailable":true}""",
        ["/api/planning/learning-goals"] = "[]",
        [Topics] = $$"""[{"id":"{{Topic}}","name":"Photosynthese","position":0,"subtopics":[]}]""",
        [Documents] = "[]",
        ["/api/flashcards/cards/today"] = """{"cards":[],"remainingDue":0,"newCardLimitReached":false,"masteryAvailable":true}""",
        ["/api/flashcards/cards/counts"] = """{"topics":[]}""",
        ["/api/learningengine/mastery"] = $$"""{"ruleVersion":2,"topics":[{"topicId":"{{Topic}}","mastery":30,"state":"weakness","lastAnswerId":null}]}""",
        ["/api/statistics"] = """{"activeTime":{"todaySeconds":60,"weekSeconds":60},"learning":{"answeredQuestions":1,"accuracyPercent":100,"strongest":[],"weakest":[]}}""",
    };

    private readonly SlowHost host = new(path => Answers[path]);

    [Fact]
    public async Task Home_NeverHasMoreThanThreeCallsAtOnce()
    {
        var page = RenderHome();

        // One at a time, the others stay open
        for (var answered = 0; answered < Answers.Count; answered++)
        {
            await UntilAsync(() => host.Open.Length > 0);
            host.AnswerFirst();
            await UntilAsync(() => host.Asked.Length - host.Open.Length > answered);
        }

        page.WaitForAssertion(() => AssertComplete(page), Soon);
        Assert.True(host.Most.Length == 3, $"At once: {string.Join(", ", host.Most)}");

        // Nothing twice, the weaknesses take the names from the plan
        Assert.Equal(Answers.Keys.Order(), host.Asked.Order());
    }

    [Fact]
    public void ThePlan_ComesFirst()
    {
        var page = RenderHome();
        Assert.Equal([Plan, Topics, Documents], host.Asked);

        // Its own two answers are enough
        host.Answer(path => path is Plan or Topics);

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".plan-block")), Soon);
    }

    [Theory]
    [InlineData("planning")]
    [InlineData("knowledge")]
    [InlineData("content")]
    [InlineData("flashcards")]
    [InlineData("learningengine")]
    [InlineData("statistics")]
    public void OneServiceHangs_TheOthersArrive(string service)
    {
        host.Answer(path => !path.StartsWith($"/api/{service}", StringComparison.Ordinal));

        var page = RenderHome();

        page.WaitForAssertion(
            () =>
            {
                AssertPlan(page, service is not ("planning" or "knowledge"));
                AssertCards(page, service != "flashcards");
                AssertNumbers(page, service != "statistics");
                AssertWeaknesses(page, service is not ("knowledge" or "learningengine"));
            },
            Soon);
    }

    // Three hanging calls take every place, the rest still comes after their timeout
    [Fact]
    public async Task EveryPlaceHangs_TheRestArrivesAfterwards()
    {
        host.Answer(path => path is not (Plan or Topics or Documents));

        var page = RenderHome(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(
            () =>
            {
                AssertCards(page, arrived: true);
                AssertNumbers(page, arrived: true);
                Assert.Contains(FeedbackTexts.Connection.Retry, page.Markup, StringComparison.Ordinal);
            },
            Soon);
        await UntilAsync(() => host.Asked.Contains("/api/learningengine/mastery"));
    }

    // WaitForAssertion only looks again after a render
    private static async Task UntilAsync(Func<bool> done)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        late.CancelAfter(Soon);
        while (!done())
        {
            await Task.Delay(10, late.Token);
        }
    }

    private static void AssertComplete(IRenderedComponent<Home> page)
    {
        AssertPlan(page, arrived: true);
        AssertCards(page, arrived: true);
        AssertNumbers(page, arrived: true);
        AssertWeaknesses(page, arrived: true);
    }

    private static void AssertPlan(IRenderedComponent<Home> page, bool arrived) =>
        Assert.Equal(arrived ? 1 : 0, page.FindAll(".plan-block").Count);

    private static void AssertCards(IRenderedComponent<Home> page, bool arrived) =>
        Assert.Equal(arrived ? 0 : 1, page.FindAll(".due-cards .loading").Count);

    private static void AssertNumbers(IRenderedComponent<Home> page, bool arrived) =>
        Assert.Equal(arrived ? 1 : 0, page.FindAll(".numbers-time").Count);

    private static void AssertWeaknesses(IRenderedComponent<Home> page, bool arrived) =>
        Assert.Equal(arrived ? 1 : 0, page.FindAll(".weakness-link").Count);

    private IRenderedComponent<Home> RenderHome(TimeSpan? timeout = null)
    {
        var limit = new CallLimit();
        HttpClient Client() => host.Client(limit, timeout);
        AddAuthorization().SetAuthorized("Lernfuchs");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<ITodayPlan>(new HttpTodayPlan(Client()));
        Services.AddSingleton<ILearningMaterial>(new HttpLearningMaterial(Client()));
        Services.AddSingleton<ILearningGoals>(new HttpLearningGoals(Client()));
        Services.AddSingleton<ICards>(new HttpCards(Client()));
        Services.AddSingleton<IHomeStatistics>(new HttpHomeStatistics(Client()));
        var progress = new HttpLearningProgress(Client());
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton(new AnswerSync(progress));
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Home>();
    }
}