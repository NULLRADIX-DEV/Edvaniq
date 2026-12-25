using System.Globalization;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;

namespace Edvaniq.Client.UI.Pages;

// Text tells topics with the same name apart, Name is the topic alone
public sealed record TopicChoice(Guid Id, string Name, string Text)
{
    // Flashcards refuses hidden topics
    public static IReadOnlyList<TopicChoice> Of(IReadOnlyList<TopicInfo> topics, IReadOnlyList<LearningGoalInfo> goals)
    {
        TopicChoice ToChoice(TopicInfo topic, Guid id, string name, string? parent)
        {
            var goal = goals.Count > 1 ? goals.FirstOrDefault(goal => goal.Id == topic.LearningGoalId)?.Name : null;
            var where = string.Join(", ", new[] { parent, goal }.OfType<string>());
            return new(id, name, where.Length == 0 ? name : $"{name} ({where})");
        }

        return
        [
            .. topics.Where(topic => !topic.Hidden).SelectMany(topic => topic.Subtopics.Where(subtopic => !subtopic.Hidden)
                .Select(subtopic => ToChoice(topic, subtopic.Id, subtopic.Name, string.Format(CultureInfo.InvariantCulture, FeedbackTexts.TopicDirectory.SubtopicOf, topic.Name)))
                .Prepend(ToChoice(topic, topic.Id, topic.Name, null))),
        ];
    }
}