using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #447: GET /cards/due. Tests share the clock, it only goes forward.
public sealed class DueCountTests(ReviewFactory service) : IClassFixture<ReviewFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private DateTime Now => service.Time.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task Count_CoversEveryGoalAndTopic_AndOnlyTheUsersOwnCards()
    {
        var bob = $"bob-{Guid.NewGuid():N}";
        var (school, hobby) = (Guid.NewGuid(), Guid.NewGuid());
        var (optics, waves, chess, done) = (Topic(_alice, school), Topic(_alice, school), Topic(_alice, hobby), Topic(_alice, school));
        var foreign = Topic(bob, Guid.NewGuid());
        await StoreAsync(
            optics, waves, chess, done, foreign,
            NewCard(optics), NewCard(optics), Overdue(optics), Overdue(waves), NewCard(chess), DueTomorrow(chess), DueTomorrow(done),
            NewCard(foreign));

        AssertDue([new(school, optics.TopicId, 3, 2), new(school, waves.TopicId, 1, 0), new(hobby, chess.TopicId, 1, 1)], await DueAsync(_alice));
        AssertDue([new(foreign.LearningGoalId, foreign.TopicId, 1, 1)], await DueAsync(bob));
        Assert.Empty(await DueAsync($"carol-{Guid.NewGuid():N}"));
    }

    [Fact]
    public async Task PausedCards_DoNotCount()
    {
        var goal = Guid.NewGuid();
        var (topic, hidden) = (Topic(_alice, goal), Topic(_alice, goal, hidden: true));
        var gone = Topic(_alice, goal);
        var (suspended, flagged) = (Overdue(topic), Overdue(topic));
        suspended.SetSuspended(true);
        flagged.Flag(Now);
        await StoreAsync(topic, hidden, Overdue(topic), suspended, flagged, Overdue(hidden), Overdue(gone));

        AssertDue([new(goal, topic.TopicId, 1, 0)], await DueAsync(_alice));
    }

    [Fact]
    public async Task CardDueTomorrow_CountsFromFourInBerlin()
    {
        var topic = Topic(_alice, Guid.NewGuid());
        await StoreAsync(topic, DueTomorrow(topic));
        var start = StudyDay.NextStartUtc(Now);

        service.Time.Advance(start - Now - TimeSpan.FromMinutes(1));
        Assert.Empty(await DueAsync(_alice));

        service.Time.Advance(TimeSpan.FromMinutes(1));
        AssertDue([new(topic.LearningGoalId, topic.TopicId, 1, 0)], await DueAsync(_alice));
    }

    // Q1: the first call also warms up, the median of five counts.
    [Fact]
    public async Task FiveHundredCards_AreCountedWithinHalfASecond()
    {
        var topics = Enumerable.Range(0, 50).Select(_ => Topic(_alice, Guid.NewGuid())).ToList();
        await StoreAsync([.. topics, .. Enumerable.Range(0, 500).Select(number => Overdue(topics[number % 50]))]);
        await DueAsync(_alice);

        var times = new List<double>();
        for (var call = 0; call < 5; call++)
        {
            var watch = Stopwatch.StartNew();
            var due = await DueAsync(_alice);
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal((50, 500), (due.Count, due.Sum(topic => topic.DueCards)));
        }

        var median = times.Order().ElementAt(2);
        Assert.True(median < 500, $"Median {median:F1} ms, limit 500 ms.");
    }

    private static KnownTopic Topic(string owner, Guid goal, bool hidden = false) =>
        KnownTopic.Create(owner, Guid.NewGuid(), goal, hidden, Seed.Now);

    private Card NewCard(KnownTopic topic) => Card.Create(Guid.NewGuid(), topic.OwnerId, topic.TopicId, "Frage", "Antwort", Now);

    private Card Overdue(KnownTopic topic) => Reviewed(topic, CardRating.Good, Now.AddDays(-30));

    private Card DueTomorrow(KnownTopic topic) => Reviewed(topic, CardRating.Hard, Now);

    private Card Reviewed(KnownTopic topic, CardRating rating, DateTime at)
    {
        var card = NewCard(topic);
        card.Review(rating, at);
        return card;
    }

    private async Task StoreAsync(params object[] entities)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task<IReadOnlyList<DueTopicBody>> DueAsync(string user)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return (await client.GetFromJsonAsync<DueBody>("/cards/due", Cancel))!.Topics;
    }

    // MySQL sorts ids in its own way.
    private static void AssertDue(DueTopicBody[] expected, IReadOnlyList<DueTopicBody> actual) =>
        Assert.Equal(expected.OrderBy(topic => topic.TopicId), actual.OrderBy(topic => topic.TopicId));

    private sealed record DueBody(IReadOnlyList<DueTopicBody> Topics);

    private sealed record DueTopicBody(Guid LearningGoalId, Guid TopicId, int DueCards, int NewCards);
}