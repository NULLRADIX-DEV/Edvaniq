using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.ArchitectureTests;

// neither service may reference the other, a change on one side turns this red
public class CardTimeTests
{
    [Fact]
    public void PlanningAndFlashcards_CountTheSameTimePerCard() =>
        Assert.Equal(DailyCards.SecondsPerCard, TimeNeeds.SecondsPerCard);
}