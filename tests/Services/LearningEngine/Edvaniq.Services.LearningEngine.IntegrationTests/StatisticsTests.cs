using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #553: LearningEngine's part of A52 and A53
public sealed class StatisticsTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime Now = DateTime.UtcNow;

    // A52: seven topics, ten questions, seven of them right
    [Fact]
    public async Task TenQuestionsOnSevenTopics_SevenRight()
    {
        var alice = NewUser("alice");
        var topics = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        await SeedAsync(
            topics.Select(topic => Topic(alice, topic)),
            [
                .. Answers(alice, topics[0], (true, 3), (true, 3), (true, 3)),
                .. Answers(alice, topics[1], (true, 3), (true, 2)),
                .. Answers(alice, topics[2], (true, 3)),
                .. Answers(alice, topics[3], (true, 1)),
                .. Answers(alice, topics[4], (false, 1)),
                .. Answers(alice, topics[5], (false, 2)),
                .. Answers(alice, topics[6], (false, 3)),
            ]);

        var statistics = await StatisticsAsync(alice);

        Assert.Equal((10, 70), (statistics.AnsweredQuestions, statistics.AccuracyPercent));
        Assert.Equal(topics[..3], statistics.Strongest.Select(topic => topic.TopicId));
        var lowest = (await MasteriesAsync(alice)).OrderBy(topic => topic.Mastery).ThenBy(topic => topic.TopicId).Take(3);
        Assert.Equal(lowest, statistics.Weakest);
        Assert.Equal(topics[4..].Order(), statistics.Weakest.Select(topic => topic.TopicId).Order());
    }

    // A53: hidden the weakest topic is gone with its answers, shown again it's back as it was
    [Fact]
    public async Task HiddenTopic_IsLeftOut_AndComesBackUnchanged()
    {
        var alice = NewUser("alice");
        var topics = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        await SeedAsync(
            topics.Select(topic => Topic(alice, topic)),
            [
                .. Answers(alice, topics[0], (false, 2), (false, 2)),
                .. Answers(alice, topics[1], (false, 2)),
                .. Answers(alice, topics[2], (true, 2)),
                .. Answers(alice, topics[3], (true, 2), (true, 2)),
            ]);
        var before = await StatisticsAsync(alice);
        Assert.Equal((6, 50, topics[0]), (before.AnsweredQuestions, before.AccuracyPercent, before.Weakest[0].TopicId));

        await HideAsync(topics[0], hidden: true);
        var hidden = await StatisticsAsync(alice);
        await HideAsync(topics[0], hidden: false);

        Assert.Equal((4, 75), (hidden.AnsweredQuestions, hidden.AccuracyPercent));
        Assert.Equal(topics[1..], hidden.Weakest.Select(topic => topic.TopicId));
        AssertSame(before, await StatisticsAsync(alice));
    }

    [Fact]
    public async Task FlaggedQuestion_CountsAgainOnceReleased()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        var answers = Answers(alice, topic, (true, 2), (true, 2), (false, 2)).ToList();
        await SeedAsync([Topic(alice, topic)], answers);
        var before = await StatisticsAsync(alice);
        Assert.Equal((3, 67), (before.AnsweredQuestions, before.AccuracyPercent));

        await ChangeAsync(db => db.FlaggedItems.Add(FlaggedItem.Create(alice, answers[2].ItemId, topic, Now)));
        var flagged = await StatisticsAsync(alice);
        await ChangeAsync(db => db.FlaggedItems.IgnoreQueryFilters().Single(item => item.OwnerId == alice).Take(topic, Now, Now.AddMinutes(1)));

        Assert.Equal((2, 100), (flagged.AnsweredQuestions, flagged.AccuracyPercent));
        Assert.True(flagged.Weakest[0].Mastery > before.Weakest[0].Mastery);
        AssertSame(before, await StatisticsAsync(alice));
    }

    [Fact]
    public async Task WithoutData_EverythingIsEmpty_NotAnError()
    {
        var alice = NewUser("alice");
        AssertSame(new Statistics(0, null, [], []), await StatisticsAsync(alice));

        await SeedAsync([Topic(alice, Guid.NewGuid())], []);

        AssertSame(new Statistics(0, null, [], []), await StatisticsAsync(alice));
    }

    // #586: neither the count nor the accuracy nor a topic of someone else
    [Fact]
    public async Task EachUser_GetsOnlyTheirOwnNumbers()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var (hers, his) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, hers), Topic(bob, his)],
            [.. Answers(alice, hers, (true, 2), (false, 2)), .. Answers(bob, his, (true, 2), (true, 2), (true, 2))]);

        var ofAlice = await StatisticsAsync(alice);
        var ofBob = await StatisticsAsync(bob);

        Assert.Equal((2, 50, hers), (ofAlice.AnsweredQuestions, ofAlice.AccuracyPercent, Assert.Single(ofAlice.Strongest).TopicId));
        Assert.Equal((3, 100, his), (ofBob.AnsweredQuestions, ofBob.AccuracyPercent, Assert.Single(ofBob.Weakest).TopicId));
        AssertSame(new Statistics(0, null, [], []), await StatisticsAsync(NewUser("carol")));
    }

    [Fact]
    public async Task Request_WithoutToken_IsRejected()
    {
        using var client = service.CreateClient();
        using var response = await client.GetAsync("/statistics", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static KnownTopic Topic(string owner, Guid topicId) => KnownTopic.Create(owner, topicId, Guid.NewGuid(), hidden: false);

    // One answer a minute, ending a few minutes ago
    private static IEnumerable<LearningRecord> Answers(string owner, Guid topicId, params (bool Correct, int Difficulty)[] answers) =>
        answers.Select((answer, index) => LearningRecord.Create(
            Guid.NewGuid(), owner, topicId, Guid.NewGuid(), null, answer.Correct, answer.Difficulty, null, Mode.Practice,
            Now.AddMinutes(index - answers.Length - 1)));

    private static void AssertSame(Statistics expected, Statistics actual)
    {
        Assert.Equal((expected.AnsweredQuestions, expected.AccuracyPercent), (actual.AnsweredQuestions, actual.AccuracyPercent));
        Assert.Equal(expected.Strongest, actual.Strongest);
        Assert.Equal(expected.Weakest, actual.Weakest);
    }

    private Task SeedAsync(IEnumerable<KnownTopic> topics, IEnumerable<LearningRecord> records) => ChangeAsync(db =>
    {
        db.KnownTopics.AddRange(topics);
        db.LearningRecords.AddRange(records);
    });

    private Task HideAsync(Guid topicId, bool hidden) => ChangeAsync(db =>
        db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.TopicId == topicId)
            .ExecuteUpdate(change => change.SetProperty(topic => topic.Hidden, hidden)));

    private async Task ChangeAsync(Action<LearningEngineDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        change(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private Task<Statistics> StatisticsAsync(string user) => GetAsync<Statistics>(user, "/statistics");

    private async Task<List<Entry>> MasteriesAsync(string user) => (await GetAsync<Masteries>(user, "/mastery")).Topics;

    private async Task<T> GetAsync<T>(string user, string path)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return (await client.GetFromJsonAsync<T>(path, TestContext.Current.CancellationToken))!;
    }

    private sealed record Statistics(int AnsweredQuestions, int? AccuracyPercent, List<Entry> Strongest, List<Entry> Weakest);

    private sealed record Masteries(List<Entry> Topics);

    private sealed record Entry(Guid TopicId, int Mastery, string State);
}