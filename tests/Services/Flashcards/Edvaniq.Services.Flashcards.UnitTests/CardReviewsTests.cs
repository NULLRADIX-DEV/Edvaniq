using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Testing;

using CardRating = Edvaniq.Services.Flashcards.Domain.CardRating;

namespace Edvaniq.Services.Flashcards.UnitTests;

// The rules of a review. ReviewTests shows them against the real database.
public class CardReviewsTests
{
    private readonly Card _card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Frage", "Antwort", DateTime.UtcNow);
    private readonly TestTime _time = new();
    private readonly FakeAnswers _answers;
    private readonly FakeOutbox _outbox = new();
    private readonly CardReviews _reviews;

    public CardReviewsTests()
    {
        _answers = new FakeAnswers(_card);
        _reviews = new CardReviews(_answers, _outbox, _time);
    }

    [Theory]
    [InlineData(CardRating.Again, false)]
    [InlineData(CardRating.Hard, true)]
    [InlineData(CardRating.Good, true)]
    [InlineData(CardRating.Easy, true)]
    public async Task OnlyAgain_CountsAsWrong(CardRating rating, bool correct)
    {
        await ReviewAsync(1, rating);

        var sent = Assert.Single(_outbox.Reviewed);
        Assert.Equal((correct, rating.ToString()), (sent.Correct, sent.Rating.ToString()));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1200, 1200)]
    [InlineData(int.MaxValue, Answer.MaxResponseTimeMs)]
    public async Task ResponseTime_StaysWithinAnHour(int measured, int stored)
    {
        await ReviewAsync(1, CardRating.Good, measured);

        Assert.Equal(stored, Assert.Single(_outbox.Reviewed).ResponseTimeMs);
    }

    [Theory]
    [InlineData(0, ReviewError.Expired)]
    [InlineData(1, null)]
    [InlineData(2, ReviewError.WrongNumber)]
    public async Task Number_HasToBeTheNextOne(int number, ReviewError? error)
    {
        var reviewed = await ReviewAsync(number, CardRating.Good);

        Assert.Equal(error, reviewed.Error);
        Assert.Equal(error is null ? 1 : 0, _outbox.Reviewed.Count);
    }

    [Fact]
    public async Task PausedCard_IsNotRated_ButStillGivesItsAnswer()
    {
        var first = await ReviewAsync(1, CardRating.Good);
        _answers.Learnable = false;

        var again = await ReviewAsync(1, CardRating.Good);
        var next = await ReviewAsync(2, CardRating.Good);

        Assert.Same(first.Answer, again.Answer);
        Assert.Equal(ReviewError.NotFound, next.Error);
        Assert.Single(_outbox.Reviewed);
    }

    [Fact]
    public async Task ChangedText_KeepsCountingTheReviews()
    {
        await ReviewAsync(1, CardRating.Good);

        _card.ChangeText("Neue Frage", "Antwort");

        Assert.Equal(2, _card.NextReviewNumber);
    }

    [Fact]
    public async Task AlwaysLosing_GivesUp()
    {
        _answers.Conflicts = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ReviewAsync(1, CardRating.Good));
    }

    private Task<Reviewed> ReviewAsync(int number, CardRating rating, int responseTimeMs = 0) =>
        _reviews.ReviewAsync(_card.Id, new CardReview(number, rating, responseTimeMs, null), TestContext.Current.CancellationToken);

    private sealed class FakeAnswers(Card card) : IAnswers
    {
        private readonly List<Answer> _stored = [];

        public bool Learnable { get; set; } = true;

        public bool Conflicts { get; set; }

        // After a conflict the real one reads the card anew.
        public Task<Card?> FindCardAsync(Guid cardId, CancellationToken cancellationToken) =>
            Task.FromResult<Card?>(Conflicts ? Card.Create(card.Id, card.OwnerId, card.TopicId, card.Front, card.Back, card.CreatedAt) : card);

        public Task<bool> IsLearnableAsync(Guid cardId, CancellationToken cancellationToken) => Task.FromResult(Learnable);

        public Task<Answer?> FindAsync(Guid cardId, int number, CancellationToken cancellationToken) =>
            Task.FromResult(_stored.SingleOrDefault(answer => answer.CardId == cardId && answer.Number == number));

        public void Add(Answer answer)
        {
            if (!Conflicts)
            {
                _stored.Add(answer);
            }
        }

        public Task<bool> SaveAsync(CancellationToken cancellationToken) => Task.FromResult(!Conflicts);
    }

    private sealed class FakeOutbox : IEventOutbox
    {
        public List<CardReviewed> Reviewed { get; } = [];

        public void Add(IIntegrationEvent integrationEvent) => Reviewed.Add((CardReviewed)integrationEvent);
    }
}