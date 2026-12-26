using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using Mode = Edvaniq.Services.LearningEngine.Domain.Mode;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// A84: a flagged question or card drops out of the mastery, whatever arrives first
public sealed class ItemFlaggedTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly DateTime Now = DateTime.UtcNow;

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    // One wrong answer on the flagged item and one right on another, only the right one counts
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Flag_BeforeBetweenOrAfterTheAnswers_EndsTheSame(int answersBeforeTheFlag)
    {
        var alice = NewUser("alice");
        var (topic, flagged) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], []);
        AnswerRecorded[] answers = [Answer(alice, topic, flagged, correct: false, 3), Answer(alice, topic, Guid.NewGuid(), correct: true, 2)];

        foreach (var answer in answers[..answersBeforeTheFlag])
        {
            await DeliverAsync(answer);
        }

        await DeliverAsync(new ItemFlagged(alice, flagged, topic, Now));
        foreach (var answer in answers[answersBeforeTheFlag..])
        {
            await DeliverAsync(answer);
        }

        Assert.Equal((62, "building"), await StandingAsync(alice, topic));
        Assert.Equal(2, Query(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == alice)));
    }

    // The answers already count without the item, a second flag must not move them again
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlagDeliveredTwice_OrSentTwice_ChangesNothingMore(bool card)
    {
        var alice = NewUser("alice");
        var (topic, flagged) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, topic)],
            [Record(alice, topic, Now.AddMinutes(-3), true), Record(alice, topic, Now.AddMinutes(-2), false, flagged)]);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await FlagAsync(alice, flagged, topic, card, messageId);
            await WaitForAsync(() => InboxEntries(messageId) == 1, "The flag was not handled.");
            var once = await StandingAsync(alice, topic);
            await FlagAsync(alice, flagged, topic, card, messageId);
            var again = await FlagAsync(alice, flagged, topic, card);

            // One consumer, in order: once the second event is through, so is the duplicate
            await WaitForAsync(() => InboxEntries(again) == 1, "The second flag was not handled.");
            Assert.Equal((62, "building"), once);
            Assert.Equal(once, await StandingAsync(alice, topic));
            Assert.Equal(1, InboxEntries(messageId));
            Assert.Equal(1, Query(db => db.FlaggedItems.IgnoreQueryFilters().Count(item => item.OwnerId == alice)));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    // The failed card never counts, whether its flag or its rating comes first
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FlaggedCard_BeforeOrAfterItsRating_DropsOut(bool flaggedFirst)
    {
        var alice = NewUser("alice");
        var (topic, card) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, Now.AddMinutes(-3), true)]);
        var flag = new Flashcards.Contracts.ItemFlagged(alice, card, topic, Now);
        var review = new Flashcards.Contracts.CardReviewed(
            Flashcards.Contracts.CardReviewed.CurrentVersion, alice, topic, card, null, Guid.NewGuid(), false, null, 3200, null,
            Flashcards.Contracts.Mode.Practice, Now.AddMinutes(-2), Flashcards.Contracts.CardRating.Again);

        if (flaggedFirst)
        {
            await DeliverAsync(flag);
            await DeliverAsync(review);
        }
        else
        {
            await DeliverAsync(review);
            Assert.Equal((59, "building"), await StandingAsync(alice, topic));
            await DeliverAsync(flag);
        }

        Assert.Equal((62, "building"), await StandingAsync(alice, topic));
        Assert.Equal(2, Query(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == alice)));
    }

    [Fact]
    public async Task FlagOfAnotherUser_ChangesNothing()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, Now.AddMinutes(-1), false, item)]);

        await DeliverAsync(new ItemFlagged(bob, item, topic, Now));

        Assert.Equal((37, "weakness"), await StandingAsync(alice, topic));
    }

    // A card can change its topic, the answers from before stay with the old one
    [Fact]
    public async Task FlagNamingAnotherTopic_StillTakesTheAnswersOut()
    {
        var alice = NewUser("alice");
        var (old, current, item) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, old), Topic(alice, current)],
            [Record(alice, old, Now.AddMinutes(-2), true), Record(alice, old, Now.AddMinutes(-1), false, item)]);

        await DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, item, current, Now));

        Assert.Equal((62, "building"), await StandingAsync(alice, old));
    }

    [Fact]
    public async Task EveryQuery_LeavesTheItemOut()
    {
        var alice = NewUser("alice");
        var (goal, weak, decayed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, weak, goal), Topic(alice, decayed, goal)],
            [
                Record(alice, weak, Now.AddMinutes(-9), true),
                Record(alice, weak, Now.AddMinutes(-8), false, wrong),
                Record(alice, weak, Now.AddMinutes(-7), false, wrong),
                .. Enumerable.Range(0, 4).Select(minute => Record(alice, decayed, Now.AddDays(-30).AddMinutes(minute), true, right)),
            ]);
        Assert.Contains(weak.ToString(), await GetAsync(alice, $"/mastery/weak-and-secure?learningGoalId={goal}"), StringComparison.Ordinal);
        Assert.Contains(decayed.ToString(), await GetAsync(alice, $"/mastery/decayed?learningGoalId={goal}"), StringComparison.Ordinal);

        await DeliverAsync(new ItemFlagged(alice, wrong, weak, Now));
        await DeliverAsync(new ItemFlagged(alice, right, decayed, Now));

        Assert.Equal((62, "building"), await StandingAsync(alice, weak));
        Assert.Equal((50, "new"), await StandingAsync(alice, decayed));
        Assert.DoesNotContain(weak.ToString(), await GetAsync(alice, $"/mastery/weak-and-secure?learningGoalId={goal}"), StringComparison.Ordinal);
        Assert.DoesNotContain(decayed.ToString(), await GetAsync(alice, $"/mastery/decayed?learningGoalId={goal}"), StringComparison.Ordinal);
        using var list = JsonDocument.Parse(await GetAsync(alice, $"/mastery?learningGoalId={goal}"));
        Assert.Equal(
            new[] { (weak, 62), (decayed, 50) }.Order(),
            list.RootElement.GetProperty("topics").EnumerateArray()
                .Select(topic => (topic.GetProperty("topicId").GetGuid(), topic.GetProperty("mastery").GetInt32())).Order());
    }

    // Answers from before, during and after the flag all count again
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasedItem_CountsAsIfItWasNeverFlagged(bool decayed)
    {
        var alice = NewUser("alice");
        var item = Guid.NewGuid();
        var (released, twin) = (Topic(alice, Guid.NewGuid()), Topic(alice, Guid.NewGuid()));
        var first = Now.AddDays(decayed ? -20 : -2);
        List<LearningRecord> Answers(KnownTopic topic, int from, int to) =>
        [
            .. new[] { (true, false), (decayed, true), (decayed, true), (true, false), (decayed, true), (decayed, true) }
                .Select((answer, hour) => Record(
                    alice, topic.TopicId, first.AddHours(hour), answer.Item1, answer.Item2 && topic == released ? item : null))
                .Skip(from).Take(to - from),
        ];
        await SeedAsync([released, twin], [.. Answers(released, 0, 2), .. Answers(twin, 0, 2)]);
        await DeliverAsync(new ItemFlagged(alice, item, released.TopicId, first.AddMinutes(90)));
        await SeedAsync([], [.. Answers(released, 2, 4), .. Answers(twin, 2, 4)]);
        Assert.NotEqual(await StandingAsync(alice, twin.TopicId), await StandingAsync(alice, released.TopicId));

        await ReleaseAsync(alice, item, released.TopicId, first.AddMinutes(90), first.AddMinutes(210));
        await SeedAsync([], [.. Answers(released, 4, 6), .. Answers(twin, 4, 6)]);

        var expected = await EveryAnswerAsync(alice, twin, first);
        Assert.Contains(twin.TopicId.ToString(), await GetAsync(
            alice, $"/mastery/{(decayed ? "decayed" : "weak-and-secure")}?learningGoalId={twin.LearningGoalId}"), StringComparison.Ordinal);
        Assert.Equal(expected, await EveryAnswerAsync(alice, released, first));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Release_BeforeItsFlag_OrWithoutIt_LetsTheAnswersCount(bool card, bool flagArrives)
    {
        var alice = NewUser("alice");
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, Now.AddMinutes(-1), true, item)]);

        await ReleaseAsync(alice, item, topic, Now, Now.AddSeconds(1), card);
        if (flagArrives)
        {
            var late = await FlagAsync(alice, item, topic, card);
            await WaitForAsync(() => InboxEntries(late) == 1, "The late flag was not handled.");
        }

        Assert.Equal((62, "building"), await StandingAsync(alice, topic));
    }

    [Fact]
    public async Task SecondFlag_TakesTheAnswersOutAgain_AnOldReleaseDoesNotBringThemBack()
    {
        var alice = NewUser("alice");
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, Now.AddMinutes(-1), true, item)]);
        await DeliverAsync(new ItemFlagged(alice, item, topic, Now));
        await ReleaseAsync(alice, item, topic, Now, Now.AddHours(1));
        Assert.Equal((62, "building"), await StandingAsync(alice, topic));

        await DeliverAsync(new ItemFlagged(alice, item, topic, Now.AddHours(2)));
        Assert.Equal((50, "new"), await StandingAsync(alice, topic));

        await ReleaseAsync(alice, item, topic, Now, Now.AddHours(1));
        await DeliverAsync(new ItemFlagged(alice, item, topic, Now));
        Assert.Equal((50, "new"), await StandingAsync(alice, topic));

        await ReleaseAsync(alice, item, topic, Now.AddHours(2), Now.AddHours(3));
        Assert.Equal((62, "building"), await StandingAsync(alice, topic));
    }

    // The flag comes with seven digits, the release names it with six
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleaseRightAfterTheFlag_Wins_DespiteTheRounding(bool flagFirst)
    {
        var alice = NewUser("alice");
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        var second = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        var (exact, rounded) = (second.AddTicks(1234567), second.AddTicks(1234570));
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, Now.AddMinutes(-1), true, item)]);

        if (flagFirst)
        {
            await DeliverAsync(new ItemFlagged(alice, item, topic, exact));
            Assert.Equal((50, "new"), await StandingAsync(alice, topic));
        }

        await ReleaseAsync(alice, item, topic, rounded, exact.AddTicks(1));
        await DeliverAsync(new ItemFlagged(alice, item, topic, exact));
        await DeliverAsync(new ItemFlagged(alice, item, topic, rounded));

        Assert.Equal((62, "building"), await StandingAsync(alice, topic));
    }

    // Old and new container at once during a deploy, the loser's event comes again
    [Fact]
    public async Task ItemChangedMeanwhile_FailsTheSecondSave()
    {
        var alice = NewUser("alice");
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(new ItemFlagged(alice, item, topic, Now));
        using var scope = service.Services.CreateScope();
        var stale = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        var known = stale.FlaggedItems.IgnoreQueryFilters().Single(entry => entry.OwnerId == alice);

        await ReleaseAsync(alice, item, topic, Now, Now.AddHours(1));
        known.Take(topic, Now.AddHours(2), null);

        Assert.Throws<DbUpdateConcurrencyException>(() => stale.SaveChanges());
    }

    // #446: one wrong review before the new text, one right after it
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ResetCard_KeepsOnlyTheLaterReviews_WhateverArrivesFirst(int reviewsBeforeTheReset)
    {
        var alice = NewUser("alice");
        var (topic, twin, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, topic), Topic(alice, twin)],
            [Record(alice, topic, Now.AddMinutes(-9), true), Record(alice, twin, Now.AddMinutes(-9), true)]);
        await DeliverAsync(Review(alice, twin, Guid.NewGuid(), true, Now.AddMinutes(-2)));
        Flashcards.Contracts.CardReviewed[] reviews =
            [Review(alice, topic, card, false, Now.AddMinutes(-8)), Review(alice, topic, card, true, Now.AddMinutes(-2))];

        foreach (var review in reviews[..reviewsBeforeTheReset])
        {
            await DeliverAsync(review);
        }

        await DeliverAsync(Reset(alice, card, topic, Now.AddMinutes(-5)));
        foreach (var review in reviews[reviewsBeforeTheReset..])
        {
            await DeliverAsync(review);
        }

        await DeliverAsync(Reset(alice, card, topic, Now.AddMinutes(-5)));
        await DeliverAsync(Reset(alice, card, topic, Now.AddMinutes(-20)));

        Assert.Equal(await StandingAsync(alice, twin), await StandingAsync(alice, topic));
        Assert.Equal(3, Query(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.TopicId == topic)));
        Assert.Equal(1, Query(db => db.FlaggedItems.IgnoreQueryFilters().Count(item => item.OwnerId == alice)));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ReviewAtTheTimeOfTheReset_DoesNotCount_OneMicrosecondLaterDoes(int microseconds, bool counts)
    {
        var alice = NewUser("alice");
        var (topic, card) = (Guid.NewGuid(), Guid.NewGuid());
        var resetAt = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc).AddMicroseconds(123456);
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, resetAt.AddMinutes(-5), true)]);
        var before = await StandingAsync(alice, topic);
        await DeliverAsync(Review(alice, topic, card, false, resetAt.AddMicroseconds(microseconds)));

        await DeliverAsync(Reset(alice, card, topic, resetAt));

        Assert.Equal(counts, before != await StandingAsync(alice, topic));
    }

    // An open report stays open, once released only the reviews of the new text count
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResetOfAFlaggedCard_LeavesTheReportAlone(bool flaggedFirst)
    {
        var alice = NewUser("alice");
        var (topic, twin, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(alice, topic), Topic(alice, twin)],
            [Record(alice, topic, Now.AddMinutes(-9), true), Record(alice, twin, Now.AddMinutes(-9), true)]);
        var without = await StandingAsync(alice, topic);
        await DeliverAsync(Review(alice, topic, card, false, Now.AddMinutes(-8)));
        await DeliverAsync(Review(alice, topic, card, true, Now.AddMinutes(-2)));
        await DeliverAsync(Review(alice, twin, Guid.NewGuid(), true, Now.AddMinutes(-2)));
        var flag = new Flashcards.Contracts.ItemFlagged(alice, card, topic, Now.AddMinutes(-6));
        var reset = Reset(alice, card, topic, Now.AddMinutes(-5));

        foreach (var sent in flaggedFirst ? [flag, reset] : new[] { reset, flag })
        {
            await DeliverAsync(sent);
        }

        Assert.Equal(without, await StandingAsync(alice, topic));
        Assert.Equal(1, Query(db => db.FlaggedItems.IgnoreQueryFilters().Where(item => item.OwnerId == alice).Count(FlaggedItem.IsFlagged)));

        await DeliverAsync(flag with { ReleasedAt = Now.AddMinutes(-1) });
        Assert.Equal(await StandingAsync(alice, twin), await StandingAsync(alice, topic));
        Assert.NotEqual(without, await StandingAsync(alice, topic));
    }

    // The card copied its question, but only the card starts over
    [Fact]
    public async Task ResetOfAMistakeCard_LeavesTheAnswerOnItsQuestionCounting()
    {
        var alice = NewUser("alice");
        var (topic, question, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync([Topic(alice, topic)], []);
        await DeliverAsync(Answer(alice, topic, question, correct: false, 2));
        var before = await StandingAsync(alice, topic);
        await DeliverAsync(Review(alice, topic, card, true, Now));
        Assert.NotEqual(before, await StandingAsync(alice, topic));

        await DeliverAsync(Reset(alice, card, topic, Now.AddMinutes(1)));

        Assert.Equal(before, await StandingAsync(alice, topic));
        Assert.Equal("weakness", before.State);
    }

    // Client and session result wait for answers by id, a flag must not make them wait forever
    [Fact]
    public async Task FlaggedAnswer_StillCountsAsArrived_ButNotInTheSessionResult()
    {
        var alice = NewUser("alice");
        var (topic, flagged) = (Guid.NewGuid(), Guid.NewGuid());
        var from = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);
        var counted = Record(alice, topic, from.AddMinutes(3), true);
        var last = Record(alice, topic, from.AddMinutes(6), false, flagged);
        await SeedAsync([Topic(alice, topic)], [Record(alice, topic, from.AddDays(-1), false, flagged), counted, last]);

        await DeliverAsync(new ItemFlagged(alice, flagged, topic, Now));

        using var one = JsonDocument.Parse(await GetAsync(alice, $"/mastery/{topic}"));
        Assert.Equal(last.AnswerId, one.RootElement.GetProperty("lastAnswerId").GetGuid());
        using var result = JsonDocument.Parse(await GetAsync(
            alice, $"/mastery/changes?topicId={topic}&from=2026-12-22T09:00:00Z&to=2026-12-22T09:20:00Z&answerId={counted.AnswerId}&answerId={last.AnswerId}"));
        Assert.Equal(0, result.RootElement.GetProperty("missingAnswers").GetInt32());
        var change = Assert.Single(result.RootElement.GetProperty("topics").EnumerateArray());
        Assert.Equal((50, "new"), Standing(change.GetProperty("before")));
        Assert.Equal((62, "building"), Standing(change.GetProperty("after")));
    }

    // The daily plan asks for all topics at once, one query per topic would add up
    [Fact]
    public async Task List_ReadsTheFlagsOnce_HoweverManyTopics()
    {
        var alice = NewUser("alice");
        var topics = Enumerable.Range(0, 12).Select(_ => Topic(alice, Guid.NewGuid())).ToList();
        await SeedAsync(topics, topics.Select(topic => Record(alice, topic.TopicId, Now.AddMinutes(-1), true)));
        var commands = new CommandLog();
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<LearningEngineDbContext>(options => options.AddInterceptors(commands))));
        await GetAsync(alice, "/mastery", host);
        commands.Texts.Clear();

        using var list = JsonDocument.Parse(await GetAsync(alice, "/mastery", host));

        Assert.Equal(12, list.RootElement.GetProperty("topics").GetArrayLength());
        Assert.Single(commands.Texts, text => text.Contains("FlaggedItems", StringComparison.Ordinal));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static KnownTopic Topic(string owner, Guid topicId, Guid? learningGoalId = null) =>
        KnownTopic.Create(owner, topicId, learningGoalId ?? Guid.NewGuid(), hidden: false);

    private static LearningRecord Record(string owner, Guid topicId, DateTime answeredAt, bool correct, Guid? itemId = null) =>
        LearningRecord.Create(Guid.NewGuid(), owner, topicId, itemId ?? Guid.NewGuid(), null, correct, 2, null, Mode.Practice, answeredAt);

    private static AnswerRecorded Answer(string user, Guid topic, Guid item, bool correct, int difficulty) =>
        new(AnswerRecorded.CurrentVersion, user, topic, item, null, Guid.NewGuid(), correct, difficulty, 4200, null,
            Assessment.Contracts.Mode.Practice, Now.AddMinutes(-1));

    private static Flashcards.Contracts.CardReviewed Review(string user, Guid topic, Guid card, bool correct, DateTime answeredAt) =>
        new(Flashcards.Contracts.CardReviewed.CurrentVersion, user, topic, card, null, Guid.NewGuid(), correct, null, 3200, null,
            Flashcards.Contracts.Mode.Practice, answeredAt, correct ? Flashcards.Contracts.CardRating.Good : Flashcards.Contracts.CardRating.Again);

    private static Flashcards.Contracts.ItemFlagged Reset(string user, Guid card, Guid topic, DateTime resetAt) =>
        new(user, card, topic, Now.AddDays(-1), Now.AddDays(-1), resetAt);

    private async Task SeedAsync(IEnumerable<KnownTopic> topics, IEnumerable<LearningRecord> records)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.AddRange(topics);
        db.LearningRecords.AddRange(records);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<(int Mastery, string? State)> StandingAsync(string user, Guid topic)
    {
        using var json = JsonDocument.Parse(await GetAsync(user, $"/mastery/{topic}"));
        return Standing(json.RootElement);
    }

    private static (int Mastery, string? State) Standing(JsonElement json) =>
        (json.GetProperty("mastery").GetInt32(), json.GetProperty("state").GetString());

    private async Task<string> GetAsync(string user, string path, WebApplicationFactory<Program>? host = null)
    {
        using var client = (host ?? service).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private Task<Guid> FlagAsync(string user, Guid item, Guid topic, bool card, Guid? messageId = null) => card
        ? PublishAsync(new Flashcards.Contracts.ItemFlagged(user, item, topic, Now), messageId)
        : PublishAsync(new ItemFlagged(user, item, topic, Now), messageId);

    private Task ReleaseAsync(string user, Guid item, Guid topic, DateTime flaggedAt, DateTime releasedAt, bool card = false) => card
        ? DeliverAsync(new Flashcards.Contracts.ItemFlagged(user, item, topic, flaggedAt, releasedAt))
        : DeliverAsync(new ItemFlagged(user, item, topic, flaggedAt, releasedAt));

    // Everything the service says about a topic alone in its goal, without the ids
    private async Task<List<string>> EveryAnswerAsync(string user, KnownTopic topic, DateTime first)
    {
        var goal = $"learningGoalId={topic.LearningGoalId}";
        var window = $"from={first.AddMinutes(30):O}&to={first.AddHours(6):O}";
        var last = Query(db => db.LearningRecords.IgnoreQueryFilters()
            .Where(record => record.TopicId == topic.TopicId).OrderByDescending(record => record.AnsweredAt).First().AnswerId);
        var bodies = new List<string>();
        foreach (var path in new[]
        {
            $"/mastery/{topic.TopicId}", $"/mastery?{goal}", $"/mastery/decayed?{goal}", $"/mastery/weak-and-secure?{goal}",
            $"/mastery/changes?topicId={topic.TopicId}&{window}&answerId={last}",
        })
        {
            bodies.Add((await GetAsync(user, path))
                .Replace(topic.TopicId.ToString(), "topic", StringComparison.Ordinal)
                .Replace(last.ToString(), "last", StringComparison.Ordinal));
        }

        return bodies;
    }

    private async Task DeliverAsync<TEvent>(TEvent integrationEvent)
        where TEvent : notnull
    {
        var messageId = await PublishAsync(integrationEvent);
        await WaitForAsync(() => InboxEntries(messageId) == 1, $"{typeof(TEvent)} was not handled.");
    }

    private async Task<Guid> PublishAsync<TEvent>(TEvent integrationEvent, Guid? messageId = null)
        where TEvent : notnull
    {
        var id = messageId ?? Guid.NewGuid();
        await Broker.PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(TEvent)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null),
            TestContext.Current.CancellationToken);
        return id;
    }

    private int InboxEntries(Guid messageId) => Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId));

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>());
    }

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    private sealed class CommandLog : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Texts { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Texts.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}