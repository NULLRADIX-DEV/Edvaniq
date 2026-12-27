using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #403: GET /mastery/changes, where the topics stood at the start and the end of a session and which of its answers
// have arrived, for Planning's session result.
public sealed class MasteryChangeTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime From = new(2026, 11, 9, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddMinutes(20);

    [Fact]
    public async Task GivesBeforeAndAfter_AndTheAnswersMissing()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        var earlier = Record(alice, topic, From.AddDays(-2), correct: false);
        var session = new[] { Record(alice, topic, From.AddMinutes(3), correct: true), Record(alice, topic, From.AddMinutes(6), correct: true) };
        await SeedAsync([Topic(alice, topic)], [earlier, .. session]);
        var missing = Guid.NewGuid();

        var changes = await ChangesAsync(alice, Query([topic], [.. session.Select(record => record.AnswerId), missing]));

        Assert.Equal(Mastery.RuleVersion, changes.RuleVersion);
        Assert.Equal(1, changes.MissingAnswers);
        var change = Assert.Single(changes.Topics);
        Assert.Equal(Entry(TopicStates.Assess([earlier], null, From)), change.Before);
        Assert.Equal(Entry(TopicStates.Assess([earlier, .. session], null, To)), change.After);
        Assert.False(change.Introduced);
    }

    // #390: a topic hidden after the session still gives its change, the result tells what happened then.
    [Fact]
    public async Task HiddenTopic_StillGivesItsChange()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        var record = Record(alice, topic, From.AddMinutes(3), correct: true);
        await SeedAsync([KnownTopic.Create(alice, topic, Guid.NewGuid(), hidden: true)], [record]);

        var changes = await ChangesAsync(alice, Query([topic], [record.AnswerId]));

        Assert.Equal(topic, Assert.Single(changes.Topics).TopicId);
        Assert.Equal(0, changes.MissingAnswers);
    }

    [Fact]
    public async Task Introduction_IsNamed()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        var unit = Guid.NewGuid();
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, From.AddMinutes(3), correct: true, session: unit)]);
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
            db.TopicIntroductions.Add(TopicIntroduction.Create(alice, topic, unit, To));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var change = Assert.Single((await ChangesAsync(alice, Query([topic], []))).Topics);

        Assert.True(change.Introduced);
        Assert.Equal("new", change.Before!.State);
        Assert.NotEqual("new", change.After!.State);
    }

    // #1368: only card records of the sessions count, however often a card came again
    [Fact]
    public async Task CardReviews_AreMissingUntilTheirRecordsAreThere()
    {
        var alice = NewUser("alice");
        var (topic, other, first, second) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, topic)],
            [
                Card(alice, topic, first),
                Card(alice, topic, first),
                Card(alice, other, second),
                Card(alice, topic, Guid.NewGuid()),
                Record(alice, topic, From.AddMinutes(4), correct: true, session: first),
            ]);
        var sessions = $"&sessionId={first}&sessionId={second}";

        var pending = await ChangesAsync(alice, Query([topic], []) + sessions + "&cardReviews=5");
        var arrived = await ChangesAsync(alice, Query([topic], []) + sessions + "&cardReviews=3");
        var fewer = await ChangesAsync(alice, Query([topic], []) + sessions + "&cardReviews=1");
        var unasked = await ChangesAsync(alice, Query([topic], []));

        Assert.Equal((2, 0, 0, 0), (pending.MissingCardReviews, arrived.MissingCardReviews, fewer.MissingCardReviews, unasked.MissingCardReviews));
        Assert.Equal(0, pending.MissingAnswers);
    }

    // A reset card was released right away, only its old answers are out
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlaggedOrResetCard_IsNotMissing(bool reset)
    {
        var alice = NewUser("alice");
        var (topic, session) = (Guid.NewGuid(), Guid.NewGuid());
        var record = Card(alice, topic, session);
        await SeedAsync([Topic(alice, topic)], [record]);
        using (var scope = service.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
            var at = From.AddMinutes(5);
            items.FlaggedItems.Add(FlaggedItem.Create(alice, record.ItemId, topic, at, reset ? at : null, reset ? at : null));
            await items.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, (await ChangesAsync(alice, Query([topic], []) + $"&sessionId={session}&cardReviews=1")).MissingCardReviews);
    }

    [Fact]
    public async Task ForeignCardReviews_AreMissing()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var (topic, session) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], [Card(alice, topic, session)]);

        Assert.Equal(1, (await ChangesAsync(bob, Query([topic], []) + $"&sessionId={session}&cardReviews=1")).MissingCardReviews);
    }

    [Theory]
    [InlineData("&sessionId={0}&cardReviews=-1", false)]
    [InlineData("&sessionId={0}&cardReviews=viele", false)]
    [InlineData("&sessionId={0}&cardReviews=10001", false)]
    [InlineData("&cardReviews=1", false)]
    [InlineData("&sessionId=heute&cardReviews=1", false)]
    [InlineData("&sessionId={0}&cardReviews=10000", true)]
    [InlineData("&cardReviews=0", true)]
    public async Task CardReviews_HaveLimits(string query, bool ok)
    {
        using var response = await GetAsync(
            NewUser("alice"), Query([Guid.NewGuid()], []) + string.Format(System.Globalization.CultureInfo.InvariantCulture, query, Guid.NewGuid()));

        Assert.Equal(ok ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SessionLimit_HoldsTwentyAndRejectsMore()
    {
        var alice = NewUser("alice");
        static string Sessions(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => $"&sessionId={Guid.NewGuid()}"));

        using var atLimit = await GetAsync(alice, Query([Guid.NewGuid()], []) + Sessions(20));
        using var over = await GetAsync(alice, Query([Guid.NewGuid()], []) + Sessions(21));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (atLimit.StatusCode, over.StatusCode));
    }

    // Bob asks with Alice's topic and answer: the topic is left out, the answer missing, like an unknown one.
    [Fact]
    public async Task ForeignTopicsAndAnswers_CountAsUnknown()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var topic = Guid.NewGuid();
        var record = Record(alice, topic, From.AddMinutes(3), correct: true);
        await SeedAsync([Topic(alice, topic)], [record]);

        var changes = await ChangesAsync(bob, Query([topic, Guid.NewGuid()], [record.AnswerId]));

        Assert.Empty(changes.Topics);
        Assert.Equal(1, changes.MissingAnswers);
    }

    [Theory]
    [InlineData("from=2026-11-09T09:00:00Z&to=2026-11-09T09:20:00Z")]
    [InlineData("topicId=x&from=2026-11-09T09:00:00Z&to=2026-11-09T09:20:00Z")]
    [InlineData("topicId=00000000-0000-0000-0000-000000000001&to=2026-11-09T09:20:00Z")]
    [InlineData("topicId=00000000-0000-0000-0000-000000000001&from=gestern&to=2026-11-09T09:20:00Z")]
    [InlineData("topicId=00000000-0000-0000-0000-000000000001&from=2026-11-09T09:20:00Z&to=2026-11-09T09:00:00Z")]
    public async Task BrokenQuery_IsABadRequest(string query)
    {
        using var response = await GetAsync(NewUser("alice"), query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnswerLimit_HoldsAHundredAndRejectsMore()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();

        using var atLimit = await GetAsync(alice, Query([topic], [.. Enumerable.Range(0, 100).Select(_ => Guid.NewGuid())]));
        using var over = await GetAsync(alice, Query([topic], [.. Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())]));

        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static KnownTopic Topic(string owner, Guid topicId) => KnownTopic.Create(owner, topicId, Guid.NewGuid(), hidden: false);

    private static LearningRecord Record(string owner, Guid topicId, DateTime answeredAt, bool correct, Guid? session = null) =>
        LearningRecord.Create(Guid.NewGuid(), owner, topicId, Guid.NewGuid(), session, correct, 2, null, Mode.Practice, answeredAt);

    private static LearningRecord Card(string owner, Guid topicId, Guid session) =>
        LearningRecord.Create(
            Guid.NewGuid(), owner, topicId, Guid.NewGuid(), session, true, null, null, Mode.Practice, From.AddMinutes(3), CardRating.Good);

    private static StandingDto Entry(TopicStanding standing) =>
        new(standing.Mastery, standing.State switch
        {
            TopicState.New => "new",
            TopicState.Weakness => "weakness",
            TopicState.Building => "building",
            _ => "secure",
        });

    private static string Query(IEnumerable<Guid> topics, IEnumerable<Guid> answers) =>
        string.Join('&', [
            .. topics.Select(topic => $"topicId={topic}"),
            .. answers.Select(answer => $"answerId={answer}"),
            "from=2026-11-09T09:00:00Z",
            "to=2026-11-09T09:20:00Z",
        ]);

    private async Task SeedAsync(IEnumerable<KnownTopic> topics, IEnumerable<LearningRecord> records)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.AddRange(topics);
        db.LearningRecords.AddRange(records);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<ChangesDto> ChangesAsync(string user, string query)
    {
        using var response = await GetAsync(user, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChangesDto>(TestContext.Current.CancellationToken))!;
    }

    private async Task<HttpResponseMessage> GetAsync(string user, string query)
    {
        using var client = service.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/mastery/changes?" + query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private sealed record ChangesDto(int RuleVersion, int MissingAnswers, int MissingCardReviews, IReadOnlyList<ChangeDto> Topics);

    private sealed record ChangeDto(Guid TopicId, StandingDto? Before, StandingDto? After, bool Introduced);

    private sealed record StandingDto(int Mastery, string State);
}