using System.Globalization;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;

namespace Edvaniq.Client.UI.Pages;

// The fields as they stand in the form.
public sealed record OutlineInput(string Subject = "", string Goal = "", string Weeks = "")
{
    public static OutlineInput Of(LearningGoalInfo goal) => new(goal.Name, goal.Goal ?? "");

    public static OutlineInput Of(TopicOutline outline) =>
        new(outline.Subject, outline.Goal ?? "", outline.Weeks.ToString(CultureInfo.InvariantCulture));

    // Only what is sure here, Content checks everything again.
    public IEnumerable<KeyValuePair<string, string>> Check()
    {
        if (string.IsNullOrWhiteSpace(Subject))
        {
            yield return new(OutlineValues.Fields.Subject, FeedbackTexts.Outline.SubjectMissing);
        }
        else if (Subject.Trim().Length > OutlineValues.SubjectMaxLength)
        {
            yield return new(OutlineValues.Fields.Subject, FeedbackTexts.Outline.TooLong);
        }

        if (Goal.Trim().Length > OutlineValues.GoalMaxLength)
        {
            yield return new(OutlineValues.Fields.Goal, FeedbackTexts.Outline.TooLong);
        }

        if (WholeWeeks is null)
        {
            yield return new(OutlineValues.Fields.Weeks, FeedbackTexts.Outline.WeeksInvalid);
        }
    }

    public OutlineRequest ToRequest(Guid learningGoalId) =>
        new(learningGoalId, Subject.Trim(), string.IsNullOrWhiteSpace(Goal) ? null : Goal.Trim(), WholeWeeks ?? 0);

    private int? WholeWeeks =>
        int.TryParse(Weeks.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var weeks) && weeks is >= 1 and <= OutlineValues.MaxWeeks
            ? weeks
            : null;
}