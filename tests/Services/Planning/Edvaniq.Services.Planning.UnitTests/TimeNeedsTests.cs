using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public class TimeNeedsTests
{
    // the table in docs/architecture.md#zeitbedarf
    [Fact]
    public void Values_AreTheDocumentedOnes() =>
        Assert.Equal((30, 60, 5, 15), (TimeNeeds.SecondsPerCard, TimeNeeds.SecondsPerQuestion, TimeNeeds.QuizMinutes, TimeNeeds.NewTopicMinutes));

    [Fact]
    public void LearnBlock_IsAsLongAsANewTopicTakes() =>
        Assert.Equal(TimeNeeds.NewTopicMinutes, StudyPlanner.BlockMinutes);
}