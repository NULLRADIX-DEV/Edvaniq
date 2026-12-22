using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.SharedKernel;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// Which cards the shared query gives, against the real database.
public sealed class DueCardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateOnly Today = StudyDay.Of(Seed.Now);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _goal = Guid.NewGuid();
    private readonly Guid _topic = Guid.NewGuid();

    [Fact]
    public async Task ReviewedCard_KeepsItsHistory_AndTheNextReviewBuildsOnIt()
    {
        await TopicsAreAsync(1, shown: [_topic]);
        var card = await AddCardAsync(_alice, _topic, (CardRating.Good, 0), (CardRating.Good, 2));

        var stored = await AsUserAsync(_alice, db => db.Cards.SingleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(Schedule(card), Schedule(stored));
        Assert.Equal(Today.AddDays(2 + 11), stored.DueOn);
        card.Review(CardRating.Hard, Seed.Now.AddDays(13));
        stored.Review(CardRating.Hard, Seed.Now.AddDays(13));
        Assert.Equal(Schedule(card), Schedule(stored));
    }

    [Fact]
    public async Task NewTodaysAndOverdueCards_AreDue_TomorrowsAreNot()
    {
        await TopicsAreAsync(1, shown: [_topic]);
        var fresh = await AddCardAsync(_alice, _topic);
        var again = await AddCardAsync(_alice, _topic, (CardRating.Again, 0));
        var today = await AddCardAsync(_alice, _topic, (CardRating.Good, -2));
        var overdue = await AddCardAsync(_alice, _topic, (CardRating.Again, -5));
        var tomorrow = await AddCardAsync(_alice, _topic, (CardRating.Hard, 0));

        Assert.Equal(Ids(fresh, again, today, overdue), await DueAsync(_alice, Today));
        Assert.Equal(Ids(fresh, again, today, overdue, tomorrow), await DueAsync(_alice, Today.AddDays(1)));
    }

    // Due on July 3 and January 17. At 03:59 in Berlin it's still the day before.
    [Theory]
    [InlineData(7, 1, 2)]
    [InlineData(1, 15, 3)]
    public async Task Card_BecomesDueAtFourInBerlin(int month, int day, int startHourUtc)
    {
        await TopicsAreAsync(1, shown: [_topic]);
        var start = new DateTime(2027, month, day, startHourUtc, 0, 0, DateTimeKind.Utc);
        var card = Card.Create(Guid.NewGuid(), _alice, _topic, "Frage", "Antwort", start);
        card.Review(CardRating.Good, start);
        await StoreAsync(card);

        Assert.Empty(await DueAsync(_alice, StudyDay.Of(start.AddDays(2).AddMinutes(-1))));
        Assert.Equal(Ids(card), await DueAsync(_alice, StudyDay.Of(start.AddDays(2))));
    }

    [Fact]
    public async Task ForeignCards_AreNotDue()
    {
        var bob = $"bob-{Guid.NewGuid():N}";
        await TopicsAreAsync(1, shown: [_topic]);
        var own = await AddCardAsync(_alice, _topic);
        await AddCardAsync(bob, _topic);

        Assert.Equal(Ids(own), await DueAsync(_alice, Today));
        Assert.Empty(await DueAsync(bob, Today));
    }

    [Fact]
    public async Task HiddenTopic_PausesItsCards_UntilItIsShownAgain()
    {
        var other = Guid.NewGuid();
        await TopicsAreAsync(1, shown: [_topic, other]);
        var card = await AddCardAsync(_alice, _topic, (CardRating.Again, 0));
        var elsewhere = await AddCardAsync(_alice, other);

        await TopicsAreAsync(2, shown: [other], hidden: [_topic]);
        Assert.Equal(Ids(elsewhere), await DueAsync(_alice, Today));

        await TopicsAreAsync(3, shown: [_topic, other]);
        Assert.Equal(Ids(card, elsewhere), await DueAsync(_alice, Today));
    }

    [Fact]
    public async Task GoneTopic_PausesItsCards_AndKeepsTheirHistory()
    {
        await TopicsAreAsync(1, shown: [_topic]);
        var card = await AddCardAsync(_alice, _topic, (CardRating.Good, -2));

        await TopicsAreAsync(2, shown: []);
        Assert.Empty(await DueAsync(_alice, Today));
        var paused = await AsUserAsync(_alice, db => db.Cards.SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Schedule(card), Schedule(paused));

        await TopicsAreAsync(3, shown: [_topic]);
        Assert.Equal(Ids(card), await DueAsync(_alice, Today));
    }

    [Fact]
    public async Task FlaggedCards_AreNotDue()
    {
        await TopicsAreAsync(1, shown: [_topic]);
        var card = await AddCardAsync(_alice, _topic);
        foreach (var flagged in new[]
        {
            Card.Create(Guid.NewGuid(), _alice, _topic, "Frage", "Antwort", Seed.Now),
            Card.Create(Guid.NewGuid(), _alice, _topic, "Frage", "Antwort", Seed.Now),
        })
        {
            flagged.Flag(Seed.Now);
            await StoreAsync(flagged);
        }

        Assert.Equal(Ids(card), await DueAsync(_alice, Today));
    }

    // Rated the given number of days after Seed.Now.
    private async Task<Card> AddCardAsync(string owner, Guid topic, params (CardRating Rating, int Day)[] reviews)
    {
        var card = Card.Create(Guid.NewGuid(), owner, topic, "Frage", "Antwort", Seed.Now);
        foreach (var (rating, day) in reviews)
        {
            card.Review(rating, Seed.Now.AddDays(day));
        }

        await StoreAsync(card);
        return card;
    }

    private async Task StoreAsync(Card card)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // What Knowledge says about Alice's goal, a higher state is newer.
    private async Task TopicsAreAsync(int state, Guid[] shown, Guid[]? hidden = null)
    {
        using var scope = service.Services.CreateScope();
        await ActivatorUtilities.CreateInstance<TopicsChangedHandler>(scope.ServiceProvider)
            .HandleAsync(new TopicsChanged(_alice, _goal, Seed.Now.AddSeconds(state), shown, hidden ?? []), TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<Guid>> DueAsync(string user, DateOnly studyDay) =>
        [.. (await AsUserAsync(user, db => db.DueCards(studyDay).Select(card => card.Id).ToListAsync(TestContext.Current.CancellationToken))).Order()];

    // The options hold on to their scope, so the scope lives as long as the context.
    private async Task<T> AsUserAsync<T>(string user, Func<FlashcardsDbContext, Task<T>> query)
    {
        using var scope = service.Services.CreateScope();
        await using var db = new FlashcardsDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<FlashcardsDbContext>>(), new FixedUser(user));
        return await query(db);
    }

    private static List<Guid> Ids(params Card[] cards) => [.. cards.Select(card => card.Id).Order()];

    private static (double?, double?, DateOnly?, DateOnly?) Schedule(Card card) =>
        (card.Stability, card.Difficulty, card.LastReviewOn, card.DueOn);

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string Id => id;
    }
}