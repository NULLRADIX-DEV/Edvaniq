using System.Net;
using System.Net.Http.Headers;

using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #365: with the retention cut to one month, a run deletes the records older than that and the answers of /mastery,
// /mastery/{id} and /mastery/decayed stay exactly the same (AC2, AC3). Portions of two records, so one topic takes
// several. The clock stands still, so before and after are the same moment.
public sealed class RetentionTests(RetentionTests.ShortRetention service) : IClassFixture<RetentionTests.ShortRetention>
{
    private static DateTime Now => ShortRetention.Clock.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task ExpiredRecords_GoInPortions_AndMasteryStaysTheSame()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var goal = Guid.NewGuid();
        var (mixed, decayed) = (Guid.NewGuid(), Guid.NewGuid());
        var bobs = Guid.NewGuid();
        await SeedAsync(
            [Topic(alice, mixed, goal), Topic(alice, decayed, goal), Topic(bob, bobs, goal)],
            [
                Record(alice, mixed, Now.AddDays(-80), true, 1),
                Record(alice, mixed, Now.AddDays(-70), false, 2),
                Record(alice, mixed, Now.AddDays(-60), true, 3),
                Record(alice, mixed, Now.AddDays(-50), false, 2),
                Record(alice, mixed, Now.AddDays(-40), false, 1),
                Record(alice, mixed, Now.AddDays(-5), true, 2),
                Record(alice, mixed, Now.AddDays(-1), true, 3),
                .. Enumerable.Range(0, 4).Select(minute => Record(alice, decayed, Now.AddDays(-45).AddMinutes(minute), true, 2)),
                Record(bob, bobs, Now.AddDays(-90), false, 2),
                Record(bob, bobs, Now.AddDays(-2), true, 2),
            ]);
        var paths = new[] { $"/mastery?learningGoalId={goal}", $"/mastery/{mixed}", $"/mastery/{decayed}", $"/mastery/decayed?learningGoalId={goal}" };
        var before = await AnswersAsync(alice, paths);
        var bobBefore = await AnswersAsync(bob, [$"/mastery/{bobs}"]);
        Assert.Contains(decayed.ToString(), before[3], StringComparison.Ordinal);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(before, await AnswersAsync(alice, paths));
        Assert.Equal(bobBefore, await AnswersAsync(bob, [$"/mastery/{bobs}"]));
        Assert.Equal(2, Query(db => Records(db, alice).Count()));
        Assert.All(Query(db => Records(db, alice).ToList()), record => Assert.True(record.AnsweredAt >= Now.AddMonths(-1)));
        Assert.Equal(1, Query(db => Records(db, bob).Count()));

        var carries = Query(db => Carries(db, alice).ToList()).OrderBy(carry => carry.TopicId).ToList();
        Assert.Equal(new[] { mixed, decayed }.Order(), carries.Select(carry => carry.TopicId));
        Assert.Equal(3, carries.Single(carry => carry.TopicId == mixed).Version);
        Assert.All(carries, carry => Assert.Equal(Mastery.RuleVersion, carry.RuleVersion));

        // A second run finds nothing more and leaves the carries as they are.
        Assert.Equal(0, Retention().RunOnce(TestContext.Current.CancellationToken));
        Assert.Equal(
            carries.Select(carry => carry.Version),
            Query(db => Carries(db, alice).ToList()).OrderBy(carry => carry.TopicId).Select(carry => carry.Version));
        Assert.Equal(before, await AnswersAsync(alice, paths));

        // Neither the run itself nor EF on its tables complains. The outbox's errors before the fixture migrates aren't its.
        Assert.DoesNotContain(
            service.Logs.Entries,
            entry => (entry.Category.Contains(nameof(LearningRecordRetention), StringComparison.Ordinal) && entry.Level >= LogLevel.Warning)
                || (entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                    && entry.Level >= LogLevel.Error
                    && entry.Text.Contains("MasteryCarries", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ExpiredRecords_OfARatedTopic_StillStartFromTheRating()
    {
        var heidi = NewUser("heidi");
        var topic = Guid.NewGuid();
        await SeedAsync(
            [Topic(heidi, topic, Guid.NewGuid())],
            [Record(heidi, topic, Now.AddDays(-50), true, 2), Record(heidi, topic, Now.AddDays(-1), true, 2)]);
        var unrated = await AnswersAsync(heidi, [$"/mastery/{topic}"]);
        Query(db =>
        {
            db.SelfAssessments.Add(SelfAssessment.Create(heidi, topic, 5, Now.AddDays(-51)));
            return db.SaveChanges();
        });
        var before = await AnswersAsync(heidi, [$"/mastery/{topic}"]);
        Assert.NotEqual(unrated, before);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(1, Query(db => Records(db, heidi).Count()));
        Assert.Equal(before, await AnswersAsync(heidi, [$"/mastery/{topic}"]));
    }

    // The run cuts through one test and takes all of another, neither topic may jump
    [Fact]
    public async Task ExpiredShortTestAnswers_StillCorrectTheStart()
    {
        var kim = NewUser("kim");
        var (cut, gone, practised) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var cutoff = Now.AddMonths(-1);
        await SeedAsync(
            [Topic(kim, cut, Guid.NewGuid()), Topic(kim, gone, Guid.NewGuid()), Topic(kim, practised, Guid.NewGuid())],
            [
                Placement(kim, cut, cutoff.AddMinutes(-1), true),
                Placement(kim, cut, cutoff.AddMinutes(1), false),
                Placement(kim, cut, cutoff.AddMinutes(2), true),
                Placement(kim, gone, cutoff.AddMinutes(-3), false),
                Placement(kim, gone, cutoff.AddMinutes(-2), false),
                Placement(kim, practised, cutoff.AddMinutes(-2), true),
                Placement(kim, practised, cutoff.AddMinutes(-1), true),
                Record(kim, practised, Now.AddDays(-1), true, 2),
            ]);
        Query(db =>
        {
            db.SelfAssessments.Add(SelfAssessment.Create(kim, cut, 2, cutoff.AddDays(-1)));
            return db.SaveChanges();
        });
        var paths = new[] { "/mastery", $"/mastery/{cut}", $"/mastery/{gone}", $"/mastery/{practised}" };
        var before = await AnswersAsync(kim, paths);
        Assert.Contains("\"mastery\":56,\"state\":\"new\"", before[1], StringComparison.Ordinal);
        Assert.Contains("\"mastery\":45,\"state\":\"new\"", before[2], StringComparison.Ordinal);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(3, Query(db => Records(db, kim).Count()));
        Assert.Equal(before, await AnswersAsync(kim, paths));
    }

    // Flagged items stay out of the carry, a topic with nothing else stays new
    [Fact]
    public async Task ExpiredAnswersOnFlaggedItems_StayUncounted()
    {
        var grace = NewUser("grace");
        var (mixed, onlyFlagged) = (Guid.NewGuid(), Guid.NewGuid());
        var wrong = Record(grace, mixed, Now.AddDays(-50), false, 3);
        var single = Record(grace, onlyFlagged, Now.AddDays(-60), false, 2);
        await SeedAsync(
            [Topic(grace, mixed, Guid.NewGuid()), Topic(grace, onlyFlagged, Guid.NewGuid())],
            [Record(grace, mixed, Now.AddDays(-55), true, 2), wrong, Record(grace, mixed, Now.AddDays(-1), true, 2), single]);
        Query(db =>
        {
            db.FlaggedItems.Add(FlaggedItem.Create(grace, wrong.ItemId, mixed, Now));
            db.FlaggedItems.Add(FlaggedItem.Create(grace, single.ItemId, onlyFlagged, Now));
            return db.SaveChanges();
        });
        var paths = new[] { "/mastery", $"/mastery/{mixed}", $"/mastery/{onlyFlagged}" };
        var before = await AnswersAsync(grace, paths);
        Assert.Contains("\"new\"", before[2], StringComparison.Ordinal);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(1, Query(db => Records(db, grace).Count()));
        Assert.Equal(before, await AnswersAsync(grace, paths));
    }

    // #446: reviews of the old text stay out of the carry too
    [Fact]
    public async Task ExpiredReviewsFromBeforeAReset_StayUncounted()
    {
        var mia = NewUser("mia");
        var (topic, card) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(mia, topic, Guid.NewGuid())],
            [
                Record(mia, topic, Now.AddDays(-60), true, 2),
                Record(mia, topic, Now.AddDays(-55), false, 3, card),
                Record(mia, topic, Now.AddDays(-50), true, 3, card),
                Record(mia, topic, Now.AddDays(-1), true, 2),
            ]);
        var paths = new[] { "/mastery", $"/mastery/{topic}" };
        var withAll = await AnswersAsync(mia, paths);
        Query(db =>
        {
            db.FlaggedItems.Add(FlaggedItem.Create(mia, card, topic, Now.AddDays(-70), Now.AddDays(-70), Now.AddDays(-52)));
            return db.SaveChanges();
        });
        var before = await AnswersAsync(mia, paths);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.NotEqual(withAll, before);
        Assert.Equal(1, Query(db => Records(db, mia).Count()));
        Assert.Equal(before, await AnswersAsync(mia, paths));
    }

    // Expired while flagged is gone for good, a younger answer on the item counts again
    [Fact]
    public async Task ReleaseAfterAnAnswerExpired_BringsOnlyTheYoungerOneBack()
    {
        var ivan = NewUser("ivan");
        var (released, twin, item) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (lastReleased, lastTwin) = (Record(ivan, released, Now.AddDays(-1), true, 2), Record(ivan, twin, Now.AddDays(-1), true, 2));
        await SeedAsync(
            [Topic(ivan, released, Guid.NewGuid()), Topic(ivan, twin, Guid.NewGuid())],
            [
                Record(ivan, released, Now.AddDays(-55), true, 2),
                Record(ivan, twin, Now.AddDays(-55), true, 2),
                Record(ivan, released, Now.AddDays(-50), false, 3, item),
                Record(ivan, released, Now.AddDays(-2), false, 3, item),
                Record(ivan, twin, Now.AddDays(-2), false, 3),
                lastReleased,
                lastTwin,
            ]);
        FlagOf(ivan, item, released, Now.AddDays(-1), null);

        Retention().RunOnce(TestContext.Current.CancellationToken);
        var whileFlagged = await AnswersAsync(ivan, [$"/mastery/{released}"]);
        FlagOf(ivan, item, released, Now.AddDays(-1), Now);

        var expected = Assert.Single(await AnswersAsync(ivan, [$"/mastery/{twin}"]))
            .Replace(twin.ToString(), released.ToString(), StringComparison.Ordinal)
            .Replace(lastTwin.AnswerId.ToString(), lastReleased.AnswerId.ToString(), StringComparison.Ordinal);
        var after = await AnswersAsync(ivan, [$"/mastery/{released}"]);
        Assert.NotEqual(whileFlagged, after);
        Assert.Equal([expected], after);
    }

    [Fact]
    public async Task AnswerOnAReleasedItem_IsCarriedWhenItExpires()
    {
        var judy = NewUser("judy");
        var (topic, item) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(judy, topic, Guid.NewGuid())],
            [Record(judy, topic, Now.AddDays(-50), true, 3, item), Record(judy, topic, Now.AddDays(-1), true, 2)]);
        FlagOf(judy, item, topic, Now.AddDays(-3), null);
        var whileFlagged = await AnswersAsync(judy, [$"/mastery/{topic}"]);
        FlagOf(judy, item, topic, Now.AddDays(-3), Now.AddDays(-2));
        var released = await AnswersAsync(judy, [$"/mastery/{topic}"]);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.NotEqual(whileFlagged, released);
        Assert.Equal(released, await AnswersAsync(judy, [$"/mastery/{topic}"]));
        Assert.Equal(1, Query(db => Records(db, judy).Count()));
    }

    // Expired cards keep their small step, a topic with nothing but cards stays new
    [Fact]
    public async Task ExpiredCards_LeaveTheMasteryAsItIs()
    {
        var heidi = NewUser("heidi");
        var (mixed, introduced, onlyCards) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            [Topic(heidi, mixed, Guid.NewGuid()), Topic(heidi, introduced, Guid.NewGuid()), Topic(heidi, onlyCards, Guid.NewGuid())],
            [
                Card(heidi, mixed, Now.AddDays(-60), CardRating.Again),
                Record(heidi, mixed, Now.AddDays(-55), true, 3),
                Card(heidi, mixed, Now.AddDays(-50), CardRating.Good),
                Card(heidi, mixed, Now.AddDays(-1), CardRating.Good),
                Card(heidi, introduced, Now.AddDays(-45), CardRating.Good),
                Card(heidi, onlyCards, Now.AddDays(-45), CardRating.Again),
            ]);
        Query(db =>
        {
            db.TopicIntroductions.Add(TopicIntroduction.Create(heidi, introduced, Guid.NewGuid(), Now.AddDays(-46)));
            return db.SaveChanges();
        });
        var paths = new[] { "/mastery", $"/mastery/{mixed}", $"/mastery/{introduced}", $"/mastery/{onlyCards}" };
        var before = await AnswersAsync(heidi, paths);
        Assert.Contains("\"new\"", before[3], StringComparison.Ordinal);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(1, Query(db => Records(db, heidi).Count()));
        Assert.Equal(before, await AnswersAsync(heidi, paths));
    }

    // Nothing older than the retention: the run keeps every record and writes no carry.
    [Fact]
    public async Task NothingExpired_WritesNoCarry()
    {
        var carol = NewUser("carol");
        var topic = Guid.NewGuid();
        await SeedAsync(
            [Topic(carol, topic, Guid.NewGuid())],
            [Record(carol, topic, Now.AddDays(-20), true, 2), Record(carol, topic, Now.AddDays(-1), false, 2)]);

        Retention().RunOnce(TestContext.Current.CancellationToken);

        Assert.Equal(2, Query(db => Records(db, carol).Count()));
        Assert.Equal(0, Query(db => Carries(db, carol).Count()));
    }

    // Recent records, so no run of another test folds them meanwhile.
    // Two runs inserting the first carry of a topic at once: the second hits the carry's key, a clash.
    [Fact]
    public async Task SecondCarryOfATopic_IsAClash()
    {
        var dave = NewUser("dave");
        var record = Record(dave, Guid.NewGuid(), Now.AddDays(-1), true, 2);
        await SeedAsync([], [record]);
        Query(db =>
        {
            db.MasteryCarries.Add(MasteryCarry.Fold(null, dave, record.TopicId, [record], null));
            return db.SaveChanges();
        });

        var exception = Assert.Throws<DbUpdateException>(() => Query(db =>
        {
            db.MasteryCarries.Add(MasteryCarry.Fold(null, dave, record.TopicId, [record], null));
            return db.SaveChanges();
        }));

        Assert.True(LearningRecordRetention.IsClash(exception));
    }

    // Two runs folding into the same carry: the second fails on its token, a clash.
    [Fact]
    public async Task CarryChangedMeanwhile_IsAClash()
    {
        var erin = NewUser("erin");
        var topic = Guid.NewGuid();
        var (first, second) = (Record(erin, topic, Now.AddDays(-2), true, 2), Record(erin, topic, Now.AddDays(-1), false, 2));
        await SeedAsync([], [first, second]);
        Query(db =>
        {
            db.MasteryCarries.Add(MasteryCarry.Fold(null, erin, topic, [first], null));
            return db.SaveChanges();
        });

        using var scope = service.Services.CreateScope();
        var stale = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        var carry = Carries(stale, erin).Single();
        Query(db =>
        {
            MasteryCarry.Fold(Carries(db, erin).Single(), erin, topic, [second], null);
            return db.SaveChanges();
        });
        MasteryCarry.Fold(carry, erin, topic, [second], null);

        Assert.True(LearningRecordRetention.IsClash(Assert.Throws<DbUpdateConcurrencyException>(() => stale.SaveChanges())));
    }

    // Any other failure on save, here a duplicate learning record, is no clash and goes up as a failure.
    [Fact]
    public async Task OtherSaveFailure_IsNoClash()
    {
        var frank = NewUser("frank");
        var record = Record(frank, Guid.NewGuid(), Now.AddDays(-1), true, 2);
        await SeedAsync([], [record]);

        var exception = Assert.Throws<DbUpdateException>(() => Query(db =>
        {
            db.LearningRecords.Add(LearningRecord.Create(
                record.AnswerId, frank, record.TopicId, Guid.NewGuid(), null, true, 2, null, Mode.Practice, Now));
            return db.SaveChanges();
        }));

        Assert.False(LearningRecordRetention.IsClash(exception));
    }

    // The fixture's run is a singleton, the hosted service is the same one.
    [Fact]
    public void TheRun_IsTheHostedService()
    {
        var hosted = service.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>();

        Assert.Contains(Retention(), hosted);
    }

    private LearningRecordRetention Retention() => service.Services.GetRequiredService<LearningRecordRetention>();

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static KnownTopic Topic(string owner, Guid topicId, Guid learningGoalId) =>
        KnownTopic.Create(owner, topicId, learningGoalId, hidden: false);

    private static LearningRecord Record(string owner, Guid topicId, DateTime answeredAt, bool correct, int difficulty, Guid? itemId = null) =>
        LearningRecord.Create(Guid.NewGuid(), owner, topicId, itemId ?? Guid.NewGuid(), null, correct, difficulty, null, Mode.Practice, answeredAt);

    private static LearningRecord Placement(string owner, Guid topicId, DateTime answeredAt, bool correct) =>
        LearningRecord.Create(
            Guid.NewGuid(), owner, topicId, Guid.NewGuid(), null, correct, 2, null, Mode.Placement, answeredAt);

    private static LearningRecord Card(string owner, Guid topicId, DateTime answeredAt, CardRating rating) =>
        LearningRecord.Create(
            Guid.NewGuid(), owner, topicId, Guid.NewGuid(), null, rating != CardRating.Again, null, null, Mode.Practice, answeredAt, rating);

    private void FlagOf(string owner, Guid itemId, Guid topicId, DateTime flaggedAt, DateTime? releasedAt) =>
        Query(db =>
        {
            var known = db.FlaggedItems.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).SingleOrDefault(item => item.ItemId == itemId);
            known?.Take(topicId, flaggedAt, releasedAt);
            if (known is null)
            {
                db.FlaggedItems.Add(FlaggedItem.Create(owner, itemId, topicId, flaggedAt, releasedAt));
            }

            return db.SaveChanges();
        });

    private static IQueryable<LearningRecord> Records(LearningEngineDbContext db, string owner) =>
        db.LearningRecords.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(record => record.OwnerId == owner);

    private static IQueryable<MasteryCarry> Carries(LearningEngineDbContext db, string owner) =>
        db.MasteryCarries.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(carry => carry.OwnerId == owner);

    private async Task SeedAsync(IEnumerable<KnownTopic> topics, IEnumerable<LearningRecord> records)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.AddRange(topics);
        db.LearningRecords.AddRange(records);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>());
    }

    // The bodies as the service sends them, so before and after compare byte for byte.
    private async Task<List<string>> AnswersAsync(string user, IEnumerable<string> paths)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        var bodies = new List<string>();
        foreach (var path in paths)
        {
            using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        return bodies;
    }

    // One month instead of twelve, portions of two, and a clock that stands still at the moment the fixture starts.
    public sealed class ShortRetention(MySqlTestServer mysql) : ServiceFactory(mysql)
    {
        public static readonly FixedClock Clock = new(DateTimeOffset.UtcNow);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder
                .UseSetting($"{LearningRecordRetentionOptions.Section}:Months", "1")
                .UseSetting($"{LearningRecordRetentionOptions.Section}:BatchSize", "2")
                .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
        }
    }

    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}