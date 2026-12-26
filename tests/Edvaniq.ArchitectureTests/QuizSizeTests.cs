using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.ArchitectureTests;

// neither service may reference the other, a change on one side turns this red
public class QuizSizeTests
{
    [Fact]
    public void Planning_AsksForNoMoreThanAssessmentTakes() =>
        Assert.Equal(BlockQuizOpener.MaxSize, SessionSteps.MaxQuizQuestions);
}