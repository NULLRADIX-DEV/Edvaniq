using System.Reflection;

using Edvaniq.Client.Core;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.ArchitectureTests;

// #548: the page uses LearningEngine's limits, a change on one side turns this red.
public class SelfAssessmentValuesTests
{
    [Fact]
    public void Scale_IsLearningEngines() =>
        Assert.Equal((SelfAssessment.Lowest, SelfAssessment.Highest), (SelfAssessmentValues.Lowest, SelfAssessmentValues.Highest));

    [Fact]
    public void OneCall_TakesAsManyTopicsAsLearningEngine()
    {
        var endpoints = Assembly.Load("Edvaniq.Services.LearningEngine.Api")
            .GetType("Edvaniq.Services.LearningEngine.Api.SelfAssessmentEndpoints", throwOnError: true)!;

        Assert.Equal(endpoints.GetField("MaxTopics", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue(), SelfAssessmentValues.MaxTopics);
    }
}