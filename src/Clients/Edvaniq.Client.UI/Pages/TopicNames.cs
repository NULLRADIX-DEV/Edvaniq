using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

public static class TopicNames
{
    // Subtopics included
    public static IReadOnlyDictionary<Guid, string> Of(IReadOnlyList<TopicInfo> topics) =>
        topics.Select(topic => (topic.Id, topic.Name))
            .Concat(topics.SelectMany(topic => topic.Subtopics).Select(subtopic => (subtopic.Id, subtopic.Name)))
            .DistinctBy(topic => topic.Id)
            .ToDictionary(topic => topic.Id, topic => topic.Name);
}