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

    [Fact]
    public void InvalidCard_IsRefused() =>
        Assert.Throws<ArgumentException>(() => Card.CreateGenerated(Guid.NewGuid(), "alice", Guid.NewGuid(), " ", "Antwort", Source, Now));
}