using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.UnitTests;

// #448: weeks of learning with the real rules, only the store is in memory and the ratings are fixed.
public class ReviewSeriesTests
{
    private const int Days = 45;

    private static readonly DateOnly Start = new(2027, 1, 4);

    // Single days and a whole week, counted from the start.
    private static readonly int[] Missed = [2, 5, 6, 11, 20, 21, 22, 23, 24, 25, 26, 33];

    private static IEnumerable<DateOnly> LearningDays => Enumerable.Range(0, Days).Except(Missed).Select(Start.AddDays);

    [Fact]
    public async Task ExamDate_CapsEveryReview_AndEveryCardComesOnceMoreTheDayBefore()
    {
        var dayBefore = Start.AddDays(Days - 1);
        var capped = new Learner(cards: 40, minutes: 120) { ExamDate = dayBefore.AddDays(1) };
        var free = new Learner(cards: 40, minutes: 120);

        foreach (var day in LearningDays)
        {
            await capped.LearnAsync(day);
            await free.LearnAsync(day);
        }

        Assert.All(capped.Answers.Where(answer => DayOf(answer) < dayBefore), answer => Assert.True(answer.DueOn <= dayBefore));
        Assert.Contains(free.Answers, answer => DayOf(answer) < dayBefore && answer.DueOn > dayBefore);
        Assert.Equal(
            capped.Cards.Select(card => card.Id).Order(),
            capped.Answers.Where(answer => DayOf(answer) == dayBefore).Select(answer => answer.CardId).Distinct().Order());
    }

    [Fact]
    public async Task NewCards_NeverExceedTheDailyLimit_NotEvenAfterMissedDays()
    {
        const int cards = 300;
        var learner = new Learner(cards, minutes: 120);
        foreach (var day in LearningDays)
        {
            await learner.LearnAsync(day);
        }

        // By the review number, so the flag on the answer is checked too.
        var started = learner.Answers.Where(answer => answer.Number == 1).CountBy(DayOf).ToDictionary();

        Assert.Equal(LearningDays.Take(cards / DailyCards.NewCardsPerDay), started.Keys.Order());
        Assert.All(started.Values, count => Assert.Equal(DailyCards.NewCardsPerDay, count));
        Assert.All(learner.Answers, answer => Assert.Equal(answer.Number == 1, answer.NewCard));
    }

    [Fact]
    public async Task Backlog_IsWorkedOffInOrder_WithinTheBudget_AndNoCardGetsLost()
    {
        const int minutes = 10;
        var learner = new Learner(cards: 60, minutes);
        HashSet<Guid> left = [];
        Dictionary<DateOnly, int> remaining = [];

        foreach (var day in LearningDays)
        {
            learner.GoTo(day);
            var due = learner.Due(day);
            var pick = await learner.TodayAsync();

            Assert.Subset(due.Select(card => card.Id).ToHashSet(), left);
            Assert.Equal(due.Count, pick.Cards.Count + pick.RemainingDue);
            AssertInOrder(learner, due, pick.Cards);

            await learner.LearnAsync(day);

            Assert.InRange(learner.Answers.Count(answer => DayOf(answer) == day), 0, DailyCards.CardsIn(minutes));
            left = [.. learner.Due(day).Select(card => card.Id)];
            remaining[day] = left.Count;
        }

        var afterTheWeek = Start.AddDays(27);
        Assert.True(remaining[afterTheWeek] > 0, "The missed week left no backlog, so this test shows nothing.");
        Assert.Equal(0, remaining[Start.AddDays(Days - 1)]);
        Assert.Equal(60, learner.Cards.Count(card => card.ReviewCount > 1));
    }

    [Fact]
    public async Task ForgottenCard_IsBackTheNextDay_WhenTheBudgetWasUsedUp()
    {
        var learner = new Learner(cards: 1, minutes: 1);
        var card = learner.Cards[0];
        learner.GoTo(Start);
        await learner.ReviewAsync(card, CardRating.Again);
        Assert.Equal([card], (await learner.TodayAsync()).Cards);
        await learner.ReviewAsync(card, CardRating.Again);

        var usedUp = await learner.TodayAsync();
        learner.GoTo(Start.AddDays(1));
        var nextDay = await learner.TodayAsync();

        Assert.Empty(usedUp.Cards);
        Assert.Equal(1, usedUp.RemainingDue);
        Assert.Equal([card], nextDay.Cards);
    }

    // An ordinary day and the two in 2027 when Berlin changes its clocks, with 04:00 there in UTC.
    [Theory]
    [InlineData("2027-01-15", 3)]
    [InlineData("2027-03-28", 2)]
    [InlineData("2027-10-31", 3)]
    public async Task StudyDay_ChangesAtFourInBerlin_ForDueCardsAndTheBudget(string date, int hourUtc)
    {
        var day = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        var four = day.ToDateTime(new TimeOnly(hourUtc, 0), DateTimeKind.Utc);
        var learner = new Learner(cards: 4, minutes: 1);
        learner.GoTo(day.AddDays(-1));
        await learner.ReviewAsync(learner.Cards[0], CardRating.Hard);

        learner.GoTo(four.AddMinutes(-1));
        Assert.Equal([learner.Cards[1]], (await learner.TodayAsync()).Cards);
        await learner.ReviewAsync(learner.Cards[1], CardRating.Easy);
        Assert.Empty((await learner.TodayAsync()).Cards);

        learner.GoTo(four);
        Assert.Equal(day, learner.Cards[0].DueOn);
        Assert.Equal([learner.Cards[0], learner.Cards[2]], (await learner.TodayAsync()).Cards);
    }

    private static DateOnly DayOf(Answer answer) => StudyDay.Of(answer.AnsweredAt);

    // Nothing left behind was due earlier, or as early in a weaker topic.
    private static void AssertInOrder(Learner learner, IReadOnlyList<Card> due, IReadOnlyList<Card> picked)
    {
        var ranks = picked.Select(Rank).ToList();
        Assert.Equal(ranks.Order(), ranks);
        var behind = due.Except(picked).Where(card => card.DueOn is not null).Select(Rank).ToList();
        if (behind.Count > 0)
        {
            Assert.True(ranks[^1].CompareTo(behind.Min()) <= 0, "A card further behind was left out.");
        }

        (DateOnly DueOn, int Mastery) Rank(Card card) =>
            card.DueOn is { } dueOn ? (dueOn, learner.Mastery[card.TopicId]) : (DateOnly.MaxValue, 0);
    }

    // One user with the store, Planning and LearningEngine in one.
    private sealed class Learner : IAnswers, ICards, IExamDates, IDailyMinutes, ITopicMastery, ICompletedGoals, IEventOutbox
    {
        private static readonly CardRating[] Pattern =
            [CardRating.Good, CardRating.Easy, CardRating.Again, CardRating.Good, CardRating.Hard, CardRating.Good, CardRating.Good];

        private readonly TestTime _time = new();
        private readonly int _minutes;
        private readonly CardReviews _reviews;
        private readonly CardsForToday _today;

        public Learner(int cards, int minutes)
        {
            _minutes = minutes;
            _reviews = new(this, this, this, _time);
            _today = new(this, this, this, this, _time);
            Guid[] topics = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            Mastery = topics.Index().ToDictionary(topic => topic.Item, topic => 80 - (topic.Index * 30));
            var created = Start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-1);
            Cards = [.. Enumerable.Range(0, cards)
                .Select(number => Card.Create(Guid.NewGuid(), "alice", topics[number % 3], $"Frage {number}", "Antwort", created.AddMinutes(number)))];
        }

        public IReadOnlyList<Card> Cards { get; }

        public List<Answer> Answers { get; } = [];

        public IReadOnlyDictionary<Guid, int> Mastery { get; }

        public DateOnly? ExamDate { get; init; }

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public void GoTo(DateTime utc) => _time.Advance(utc - _time.GetUtcNow().UtcDateTime);

        public void GoTo(DateOnly day) => GoTo(day.ToDateTime(new TimeOnly(16, 0), DateTimeKind.Utc));

        public Task<TodaysCards> TodayAsync() => _today.PickAsync(new CardsWanted([]), Cancel);

        public IReadOnlyList<Card> Due(DateOnly day) => [.. Cards.Where(card => card.DueOn is null || card.DueOn <= day)];

        public async Task ReviewAsync(Card card, CardRating rating) =>
            Assert.NotNull((await _reviews.ReviewAsync(card.Id, new(card.NextReviewNumber, rating, 0, null), Cancel)).Answer);

        // Until nothing is suggested any more.
        public async Task LearnAsync(DateOnly day)
        {
            GoTo(day);
            while ((await TodayAsync()).Cards is [var next, ..])
            {
                await ReviewAsync(next, Pattern[(next.CreatedAt.Minute + next.ReviewCount) % Pattern.Length]);
            }
        }

        Task<Card?> IAnswers.FindCardAsync(Guid cardId, CancellationToken cancellationToken) => Task.FromResult(Cards.SingleOrDefault(card => card.Id == cardId));

        Task<bool> IAnswers.IsLearnableAsync(Guid cardId, CancellationToken cancellationToken) => Task.FromResult(true);

        Task<Guid?> IAnswers.FindGoalAsync(Guid cardId, int number, CancellationToken cancellationToken) => Task.FromResult<Guid?>(Guid.Empty);

        Task<Answer?> IAnswers.FindAsync(Guid cardId, int number, CancellationToken cancellationToken) =>
            Task.FromResult(Answers.SingleOrDefault(answer => answer.CardId == cardId && answer.Number == number));

        void IAnswers.Add(Answer answer) => Answers.Add(answer);

        Task<bool> IAnswers.SaveAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        Task<IReadOnlyList<DueCard>> ICards.FindDueAsync(
            DateOnly studyDay, IReadOnlyCollection<Guid> topicIds, IReadOnlyCollection<Guid> withoutGoals, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DueCard>>([.. Due(studyDay).Select(card => new DueCard(card.Id, card.TopicId, card.DueOn, card.CreatedAt))]);

        Task<IReadOnlyList<Card>> ICards.LoadDueAsync(DateOnly studyDay, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Card>>([.. ids.Select(id => Cards.Single(card => card.Id == id))]);

        Task<ReviewsDone> ICards.CountReviewsAsync(DateOnly today, CancellationToken cancellationToken)
        {
            var done = Answers.Where(answer => DayOf(answer) == today).ToList();
            return Task.FromResult(new ReviewsDone(done.Count, done.Count(answer => answer.NewCard)));
        }

        Task<DateOnly?> IExamDates.FindAsync(Guid learningGoalId, CancellationToken cancellationToken) => Task.FromResult(ExamDate);

        Task<int?> IDailyMinutes.FindAsync(DayOfWeek day, CancellationToken cancellationToken) => Task.FromResult<int?>(_minutes);

        Task<IReadOnlyDictionary<Guid, int>?> ITopicMastery.FindAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>?>(Mastery);

        Task<IReadOnlyCollection<Guid>?> ICompletedGoals.FindAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>?>([]);

        void IEventOutbox.Add(IIntegrationEvent integrationEvent)
        {
        }

        // The rest of the store has no part in learning.
        Task<LearnedCards> ICards.CountLearnedAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<IReadOnlySet<Guid>> ICards.FindRatedInAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<Card?> ICards.FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<IReadOnlyList<DueTopic>> ICards.CountDueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<IReadOnlyList<OwnCards>> ICards.CountOwnAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<CardsWithoutTopic> ICards.WithoutTopicAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<AssignedCards> ICards.AssignWithoutTopicAsync(TopicState topic, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<AddedCards> ICards.AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<SavedMistake> ICards.SaveMistakeAsync(AnsweredQuestion question, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<Guid?> ICards.TopicOfAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<EditedCard> ICards.EditAsync(Guid id, CardText text, string? explanation, TopicState? topic, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<Card?> ICards.SetSuspendedAsync(Guid id, bool suspended, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<bool> ICards.DeleteAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}