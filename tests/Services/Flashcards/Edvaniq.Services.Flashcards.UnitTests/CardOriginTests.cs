using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

public class CardOriginTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
    private static readonly CardSource Source = new(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");

    [Fact]
    public void CardTheUserWrote_HasNoSource()
    {
        var card = Card.Create(Guid.NewGuid(), "alice", Guid.NewGuid(), "Frage", "Antwort", Now);

        Assert.Equal((CardOrigin.Own, null), (card.Origin, card.Source));
    }

    [Fact]
    public void ChangedText_StaysMarked_EvenWithTheOldTextBack()
    {
        var card = Card.CreateGenerated(Guid.NewGuid(), "alice", Guid.NewGuid(), "Frage", "Antwort", Source, Now);
        card.ChangeText(" Frage ", "Antwort");
        Assert.False(card.TextChanged);

        card.ChangeText("Meine Frage", "Antwort");
        card.ChangeText("Frage", "Antwort");

        Assert.True(card.TextChanged);
        Assert.Equal((CardOrigin.Generated, Source), (card.Origin, card.Source));
    }

    // The user's own words never reach the team, not even in the explanation.
    [Fact]
    public void ChangedExplanation_MarksTheText_AndKeepsTheHistory()
    {
        var question = Guid.NewGuid();
        var card = Card.CreateMistake("alice", Guid.NewGuid(), question, "Frage", "Antwort", " Darum. ", Source, Now);
        card.Review(CardRating.Good, Now);
        var (due, version) = (card.DueOn, card.Version);
        Assert.Equal((CardOrigin.Mistake, question, "Darum."), (card.Origin, card.QuestionId!.Value, card.Explanation));

        card.ChangeExplanation("Darum. ");
        Assert.Equal((false, version), (card.TextChanged, card.Version));

        card.ChangeExplanation(" ");

        Assert.Null(card.Explanation);
        Assert.Equal((true, version + 1, due), (card.TextChanged, card.Version, card.DueOn));
    }

    [Fact]
    public void InvalidCard_IsRefused() =>
        Assert.Throws<ArgumentException>(() => Card.CreateGenerated(Guid.NewGuid(), "alice", Guid.NewGuid(), " ", "Antwort", Source, Now));
}