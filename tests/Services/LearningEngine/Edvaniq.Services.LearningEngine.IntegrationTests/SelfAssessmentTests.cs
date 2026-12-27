using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #547: rating topics from 1 to 5 before the first answer
public sealed class SelfAssessmentTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime AMinuteAgo = DateTime.UtcNow.AddMinutes(-1);

    private readonly string alice = NewUser("alice");

    private readonly Guid goal = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A19
    [Fact]
    public async Task Ratings_SetTheStart_AndEveryTopicStaysNew()
    {
        var (known, unheard, skipped) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(Topic(known), Topic(unheard), Topic(skipped));

        var saved = await SaveAsync((known, 5), (unheard, 1));

        Assert.Equal(ById(new Entry(known, 5, false), new Entry(unheard, 1, false)), saved.Topics);
        Assert.Empty(saved.UnknownTopicIds);
        Assert.Equal((68, "new"), await MasteryAsync(known));
        Assert.Equal((42, "new"), await MasteryAsync(unheard));
        Assert.Equal((50, "new"), await MasteryAsync(skipped));
        Assert.Equal(
            ById(new Entry(known, 5, false), new Entry(unheard, 1, false), new Entry(skipped, null, false)), await ListAsync());
    }

    // One right middle answer: 76 from a start of 68, it would be 62 from the default
    [Fact]
    public async Task EveryMasteryQuery_StartsFromTheRating()
    {
        var (topic, secure) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(Topic(topic), Topic(secure));
        await SaveAsync((topic, 5), (secure, 5));
        await SeedAsync(Record(topic), Record(secure), Record(secure));

        Assert.Equal((76, "building"), await MasteryAsync(topic));
        var list = await JsonAsync($"/mastery?learningGoalId={goal}");
        Assert.Equal(76, OfTopic(list.GetProperty("topics"), topic).GetProperty("mastery").GetInt32());

        var lists = await JsonAsync($"/mastery/weak-and-secure?learningGoalId={goal}");
        Assert.Equal(secure, Assert.Single(lists.GetProperty("secure").EnumerateArray()).GetProperty("topicId").GetGuid());

        var (from, to) = (AMinuteAgo.AddMinutes(-1), AMinuteAgo.AddSeconds(1));
        var changes = await JsonAsync($"/mastery/changes?topicId={topic}&from={from:O}&to={to:O}");
        var change = OfTopic(changes.GetProperty("topics"), topic);
        Assert.Equal(68, change.GetProperty("before").GetProperty("mastery").GetInt32());
        Assert.Equal(76, change.GetProperty("after").GetProperty("mastery").GetInt32());
    }

    // Two right answers make it secure only with the rating, weeks later it has decayed
    [Fact]
    public async Task DecayedTopics_StartFromTheRatingToo()
    {
        var (rated, unrated) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(Topic(rated), Topic(unrated));
        await SaveAsync((rated, 5));
        var weeksAgo = DateTime.UtcNow.AddDays(-30);
        await SeedAsync(
            Record(rated, weeksAgo), Record(rated, weeksAgo), Record(unrated, weeksAgo), Record(unrated, weeksAgo));

        var decayed = await JsonAsync($"/mastery/decayed?learningGoalId={goal}");

        Assert.Equal(rated, Assert.Single(decayed.GetProperty("topics").EnumerateArray()).GetProperty("topicId").GetGuid());
    }

    [Fact]
    public async Task BeforeTheFirstAnswer_ARatingCanChange_AndRepeatingItDoesNothing()
    {
        var topic = Guid.NewGuid();
        await SeedAsync(Topic(topic));
        await SaveAsync((topic, 2));

        await SaveAsync((topic, 4));
        var first = Stored(topic);
        var again = await SaveAsync((topic, 4));

        Assert.Equal([new Entry(topic, 4, false)], again.Topics);
        Assert.Equal(first, Stored(topic));
        Assert.Equal((59, "new"), await MasteryAsync(topic));
    }

    // The unrated one stays unrated, and a locked topic doesn't hold up the others
    [Fact]
    public async Task AfterTheFirstAnswer_TheRatingStays()
    {
        var (rated, unrated, open) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(Topic(rated), Topic(unrated), Topic(open));
        await SaveAsync((rated, 5));
        await SeedAsync(Record(rated), Record(unrated));
        var before = (await MasteryAsync(rated), await MasteryAsync(unrated));

        var saved = await SaveAsync((rated, 1), (unrated, 1), (open, 1));

        Assert.Equal(ById(new Entry(rated, 5, true), new Entry(unrated, null, true), new Entry(open, 1, false)), saved.Topics);
        Assert.Equal(before, (await MasteryAsync(rated), await MasteryAsync(unrated)));
        Assert.Equal(saved.Topics, await ListAsync());
    }

    [Fact]
    public async Task AnswersThatExpired_KeepATopicLocked()
    {
        var topic = Guid.NewGuid();
        await SeedAsync(Topic(topic), MasteryCarry.Fold(null, alice, topic, [Record(topic, DateTime.UtcNow.AddMonths(-13))], null));

        var saved = await SaveAsync((topic, 5));

        Assert.Equal([new Entry(topic, null, true)], saved.Topics);
        Assert.Null(Stored(topic));
    }

    [Fact]
    public async Task ForeignAndUnknownTopics_LookTheSame_AndGetNoRating()
    {
        var (own, ofBob, nowhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var bob = NewUser("bob");
        await SeedAsync(Topic(own), KnownTopic.Create(bob, ofBob, goal, hidden: false));

        var saved = await SaveAsync((own, 4), (ofBob, 1), (nowhere, 1));

        Assert.Equal([new Entry(own, 4, false)], saved.Topics);
        Assert.Equal(new[] { ofBob, nowhere }.Order(), saved.UnknownTopicIds);
        Assert.Null(Stored(ofBob));
        Assert.Null(Stored(nowhere));
        Assert.Equal([new Entry(own, 4, false)], await ListAsync());
        Assert.Equal((50, "new"), await MasteryAsync(ofBob, bob));
    }

    [Fact]
    public async Task ForeignRating_StaysAsItWas()
    {
        var ofBob = Guid.NewGuid();
        var bob = NewUser("bob");
        await SeedAsync(KnownTopic.Create(bob, ofBob, goal, hidden: false), SelfAssessment.Create(bob, ofBob, 5, AMinuteAgo));
        var before = Stored(ofBob);

        var saved = await SaveAsync((ofBob, 1));

        Assert.Empty(saved.Topics);
        Assert.Equal([ofBob], saved.UnknownTopicIds);
        Assert.Equal(before, Stored(ofBob));
        Assert.Equal((68, "new"), await MasteryAsync(ofBob, bob));
    }

    [Fact]
    public async Task TheList_LeavesHiddenTopicsAndOtherGoalsOut()
    {
        var (shown, hidden, elsewhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            Topic(shown),
            KnownTopic.Create(alice, hidden, goal, hidden: true),
            KnownTopic.Create(alice, elsewhere, Guid.NewGuid(), hidden: false));

        Assert.Equal([shown], (await ListAsync()).Select(topic => topic.TopicId));
        var all = await JsonAsync("/self-assessments");
        Assert.Equal(
            new[] { shown, elsewhere }.Order(),
            all.GetProperty("topics").EnumerateArray().Select(topic => topic.GetProperty("topicId").GetGuid()));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("2.5")]
    [InlineData("\"3\"")]
    [InlineData("null")]
    public async Task AnyOtherRating_IsAProblem_AndNothingIsStored(string rating)
    {
        var (good, bad) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(Topic(good), Topic(bad));

        var error = await RejectedAsync(
            $$"""{"ratings":[{"topicId":"{{good}}","rating":3},{"topicId":"{{bad}}","rating":{{rating}}}]}""");

        Assert.Equal("ratings[1].rating", error);
        Assert.Null(Stored(good));
        Assert.Null(Stored(bad));
    }

    [Fact]
    public async Task BrokenLists_AreProblems()
    {
        var topic = Guid.NewGuid();
        await SeedAsync(Topic(topic));
        var entry = $$"""{"topicId":"{{topic}}","rating":3}""";
        var tooMany = string.Join(',', Enumerable.Range(0, 101).Select(_ => $$"""{"topicId":"{{Guid.NewGuid()}}","rating":3}"""));

        Assert.Equal("ratings[1].topicId", await RejectedAsync($$"""{"ratings":[{{entry}},{{entry}}]}"""));
        Assert.Equal("ratings[0].topicId", await RejectedAsync("""{"ratings":[{"topicId":"nope","rating":3}]}"""));
        Assert.Equal("ratings[0].topicId", await RejectedAsync("""{"ratings":[null]}"""));
        Assert.Equal("ratings", await RejectedAsync("""{"ratings":[]}"""));
        Assert.Equal("ratings", await RejectedAsync("{}"));
        Assert.Equal("ratings", await RejectedAsync($$"""{"ratings":[{{tooMany}}]}"""));
        Assert.Null(Stored(topic));
    }

    // Both insert the same row, the key turns one away and its second try updates
    [Fact]
    public async Task SavesAtOnce_AllSucceed()
    {
        var topics = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToList();
        await SeedAsync([.. topics.Select(topic => Topic(topic))]);

        await Task.WhenAll(
            SaveAsync([.. topics.Select(topic => (topic, 2))]),
            SaveAsync([.. topics.Select(topic => (topic, 2))]));

        Assert.All(await ListAsync(), topic => Assert.Equal(2, topic.Rating));
    }

    [Fact]
    public async Task WithoutAToken_NothingWorks()
    {
        using var client = service.CreateClient();
        using var read = await client.GetAsync("/self-assessments", Cancel);
        using var write = await client.PutAsJsonAsync("/self-assessments", new { ratings = Array.Empty<object>() }, Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static IEnumerable<Entry> ById(params Entry[] entries) => entries.OrderBy(entry => entry.TopicId);

    private static JsonElement OfTopic(JsonElement topics, Guid topic) =>
        topics.EnumerateArray().Single(entry => entry.GetProperty("topicId").GetGuid() == topic);

    private KnownTopic Topic(Guid topicId) => KnownTopic.Create(alice, topicId, goal, hidden: false);

    private LearningRecord Record(Guid topicId, DateTime? answeredAt = null) =>
        LearningRecord.Create(
            Guid.NewGuid(), alice, topicId, Guid.NewGuid(), null, true, 2, null, Mode.Practice, answeredAt ?? AMinuteAgo);

    private async Task SeedAsync(params object[] rows)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync(Cancel);
    }

    private (int Rating, DateTime AssessedAt)? Stored(Guid topic)
    {
        using var scope = service.Services.CreateScope();
        var row = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>()
            .SelfAssessments.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(item => item.TopicId == topic);
        return row is null ? null : (row.Rating, row.AssessedAt);
    }

    private async Task<Saved> SaveAsync(params (Guid TopicId, int Rating)[] ratings)
    {
        using var client = ClientOf(alice);
        using var response = await client.PutAsJsonAsync(
            "/self-assessments", new { ratings = ratings.Select(entry => new { entry.TopicId, entry.Rating }) }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Saved>(Cancel))!;
    }

    private async Task<string> RejectedAsync(string body)
    {
        using var client = ClientOf(alice);
        using var content = new StringContent(body, MediaTypeHeaderValue.Parse("application/json"));
        using var response = await client.PutAsync("/self-assessments", content, Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        return Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name;
    }

    private async Task<IReadOnlyList<Entry>> ListAsync() =>
        (await JsonAsync($"/self-assessments?learningGoalId={goal}")).GetProperty("topics").Deserialize<List<Entry>>(JsonSerializerOptions.Web)!;

    private async Task<(int Mastery, string? State)> MasteryAsync(Guid topic, string? user = null)
    {
        var standing = await JsonAsync($"/mastery/{topic}", user);
        return (standing.GetProperty("mastery").GetInt32(), standing.GetProperty("state").GetString());
    }

    private async Task<JsonElement> JsonAsync(string path, string? user = null)
    {
        using var client = ClientOf(user ?? alice);
        return await client.GetFromJsonAsync<JsonElement>(path, Cancel);
    }

    private HttpClient ClientOf(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed record Saved(IReadOnlyList<Entry> Topics, IReadOnlyList<Guid> UnknownTopicIds);

    private sealed record Entry(Guid TopicId, int? Rating, bool Locked);
}