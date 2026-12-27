using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #484: every call that hits a limit comes back with the gateway's sentence and the time to wait.
public sealed class HttpLimitTests
{
    private const string Sentence = "Zu viele Anfragen in kurzer Zeit. Warte einen Moment und versuch es dann noch einmal.";

    private static readonly Guid Id = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");

    private static readonly Dictionary<string, Func<HttpClient, Task<Limited>>> Calls = new()
    {
        ["budget"] = async http => Of(await new HttpDailyBudget(http).GetAsync()),
        ["budget set"] = async http => Of(await new HttpDailyBudget(http).SetAsync(30)),
        ["goals"] = async http => Of(await new HttpLearningGoals(http).ListAsync()),
        ["goal new"] = async http => Of(await new HttpLearningGoals(http).CreateAsync(new("examPreparation", "Bio", null, null, null, "de", null))),
        ["cards"] = async http => Of(await new HttpCards(http).PageAsync(Id)),
        ["new card"] = async http => Of(await new HttpCards(http).CreateAsync(new NewCard(Id, "Frage", "Antwort"))),
        ["edit card"] = async http => Of(await new HttpCards(http).EditAsync(Id, new EditedCard("Frage", "Antwort"))),
        ["suspend card"] = async http => Of(await new HttpCards(http).SuspendAsync(Id, true)),
        ["delete card"] = async http => Of(await new HttpCards(http).DeleteAsync(Id)),
        ["cards today"] = async http => Of(await new HttpCards(http).ListTodayAsync()),
        ["card review"] = async http => Of(await new HttpCards(http).ReviewAsync(new(Id, 1, CardRating.Good, 0))),
        ["card counts"] = async http => Of(await new HttpCards(http).CountAsync()),
        ["cards without topic"] = async http => Of(await new HttpCards(http).WithoutTopicAsync()),
        ["assign all cards"] = async http => Of(await new HttpCards(http).AssignAllAsync(Id)),
        ["move card"] = async http => Of(await new HttpCards(http).MoveAsync(
            new CardInfo(Id, Id, CardText.Own("Frage"), CardText.Own("Antwort"), CardOrigins.Own), Id)),
        ["own cards"] = async http => Of(await new HttpCards(http).CountOwnAsync()),
        ["removed topics"] = async http => Of(await new HttpLearningMaterial(http).RemovedTopicsAsync(Id)),
        ["documents"] = async http => Of(await new HttpLearningMaterial(http).ListDocumentsAsync()),
        ["topics"] = async http => Of(await new HttpLearningMaterial(http).ListTopicsAsync()),
        ["paste"] = async http => Of(await new HttpLearningMaterial(http).PasteAsync(null, "Text")),
        ["statistics"] = async http => Of(await new HttpHomeStatistics(http).GetAsync()),
        ["mastery"] = async http => Of(await new HttpLearningProgress(http).ListAsync()),
        ["ratings"] = async http => Of(await new HttpSelfAssessments(http).ListAsync(Id)),
        ["ratings saved"] = async http => Of(await new HttpSelfAssessments(http).SaveAsync(new Dictionary<Guid, int> { [Id] = 3 })),
        ["quota"] = async http => Of(await new HttpMaterialQuota(http).GetAsync()),
        ["ask"] = async http => Of(await new HttpQuiz(http).AskAsync(Id)),
        ["answer"] = async http => Of(await new HttpQuiz(http).AnswerAsync(Id, 1, 1000)),
        ["quiz"] = async http => Of(await new HttpQuiz(http).OpenAsync(Id, Id, 5)),
        ["checks"] = async http => Of(await new HttpQuiz(http).StartAsync(Id, null)),
        ["session"] = async http => Of(await new HttpSessions(http).GetAsync(Id)),
        ["session next"] = async http => Of(await new HttpSessions(http).AdvanceAsync(Id, 1)),
        ["result"] = async http => Of(await new HttpSessionResults(http).GetAsync(Id)),
        ["source"] = async http => Of(await new HttpSources(http).SectionAsync(Id)),
        ["today"] = async http => Of(await new HttpTodayPlan(http).GetAsync()),
        ["week"] = async http => Of(await new HttpWeekPlan(http).GetAsync()),
        ["terms"] = async http => Of(await new HttpTopicDirectory(http).TermsAsync(Id)),
        ["topic new"] = async http => Of(await new HttpTopicEntries(http).AddAsync(Id, "Photosynthese")),
        ["topic name"] = async http => Of(await new HttpTopicEntries(http).RenameAsync(Id, "Photosynthese")),
        ["outline"] = async http => Of(await new HttpTopicOutlines(http).LatestAsync(Id)),
        ["outline new"] = async http => Of(await new HttpTopicOutlines(http).RequestAsync(new(Id, "Bio", null, 4))),
        ["outline taken"] = async http => Of(await new HttpTopicOutlines(http).ConfirmAsync(Id, [new("Zelle", [])])),
        ["card"] = async http => Of(await new HttpCards(http).SaveAnswerAsync(Id)),
        ["summary"] = async http => Of(await new HttpTopicSummaries(http).GetAsync(Id, SummaryLength.Standard)),
        ["card request"] = async http => Of(await new HttpCardRequests(http).GetAsync(Id)),
    };

    public static TheoryData<string> Names => [.. Calls.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task EveryCall_SaysWhyAndHowLong(string name)
    {
        using var http = Http(Problem(Sentence, seconds: 7));

        Assert.Equal(new Limited(CallResult.Limited, Sentence, TimeSpan.FromSeconds(7)), await Calls[name](http));
    }

    // The web host's own limit answers without a body, a proxy with a page.
    [Fact]
    public async Task WithoutASentenceOrATime_BothHaveADefault()
    {
        using var http = Http(() => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        Assert.Equal(new Limited(CallResult.Limited, Sentence, TimeSpan.FromSeconds(10)), await Calls["today"](http));
    }

    [Fact]
    public async Task AVeryLongWait_IsCappedAtAMinute()
    {
        using var http = Http(Problem(Sentence, seconds: 86_400));

        Assert.Equal(TimeSpan.FromMinutes(1), (await Calls["today"](http)).Wait);
    }

    private static Limited Of<T>(CallOutcome<T> outcome) => new(outcome.Result, outcome.Problem?.Limit, outcome.RetryAfter);

    private static Func<HttpResponseMessage> Problem(string title, int seconds) => () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent($$"""{"status":429,"title":"{{title}}"}""", Encoding.UTF8, "application/problem+json"),
        };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    };

    private static HttpClient Http(Func<HttpResponseMessage> answer) =>
        new(new Handler(answer)) { BaseAddress = new Uri("https://edvaniq.test/") };

    private sealed record Limited(CallResult Result, string? Sentence, TimeSpan? Wait);

    private sealed class Handler(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer());
    }
}