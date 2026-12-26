using Edvaniq.Client.Core;
using Edvaniq.Services.Content.Application;

using TopicOutline = Edvaniq.Services.Content.Domain.TopicOutline;

namespace Edvaniq.ArchitectureTests;

// #562: the client can't reference Content, this keeps the limits on both sides equal.
public class OutlineValuesTests
{
    [Fact]
    public void Limits_AreThoseOfContent()
    {
        Assert.Equal(TopicOutline.SubjectMaxLength, OutlineValues.SubjectMaxLength);
        Assert.Equal(TopicOutline.GoalMaxLength, OutlineValues.GoalMaxLength);
        Assert.Equal(TopicOutline.MaxWeeks, OutlineValues.MaxWeeks);
        Assert.Equal(TopicOutline.DirectWeeks, OutlineValues.DirectWeeks);
        Assert.Equal(TopicOutlineGeneration.MaxTopics, OutlineValues.MaxTopics);
        Assert.Equal(TopicOutlineGeneration.MaxSubtopics, OutlineValues.MaxSubtopics);
        Assert.Equal(TopicOutlineGeneration.NameMaxLength, TopicValues.NameMaxLength);
    }
}