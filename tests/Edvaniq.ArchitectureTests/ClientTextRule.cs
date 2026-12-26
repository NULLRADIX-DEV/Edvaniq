using System.Reflection;

using Edvaniq.Client.Core;

namespace Edvaniq.ArchitectureTests;

// docs/architecture.md, "Clients": AI Markdown is MarkdownText, any other text field is listed as plain
internal static class ClientTextRule
{
    private static readonly HashSet<string> PlainText =
    [
        // names, titles and terms show exactly as they are written
        "CardText.Plain",
        "CardText.Raw",
        "DocumentInfo.Title",
        "EditedTopic.Name",
        "KeyTermInfo.Definition",
        "KeyTermInfo.Term",
        "LearningGoalInfo.Goal",
        "LearningGoalInfo.Name",
        "OutlineTopic.Name",
        "OutlineTopic.Subtopics",
        "PlanGoal.Name",
        "SectionSource.Title",
        "SubtopicInfo.Name",
        "SummarySource.DocumentTitle",
        "TopicInfo.Name",
        "TopicOutline.Areas",
        "TopicOutline.Goal",
        "TopicOutline.Subject",

        // the user's own document shows as its source
        "SectionSource.Text",

        // sentences of the services
        "AccountDeletionOutcome.Message",
        "CallOutcome.FieldErrors",
        "CallOutcome.Messages",
        "CallProblem.Limit",
        "CardBatch.FailureReason",
        "ConfirmOutcome.Title",
        "DocumentInfo.FailureReason",
        "MailSent.Note",
        "OutlineLesson.FailureReason",
        "OutlineNameError.Text",
        "ResendOutcome.Note",
        "ResetOutcome.Title",
        "SignInOutcome.Title",
        "TopicOutline.FailureReason",
        "TopicSummary.FailureReason",

        // fixed values, versions and trace ids
        "AccountDeletionOutcome.TraceId",
        "AskedQuestion.Type",
        "BlockQuizQuestion.Type",
        "PlacementQuestion.Type",
        "CallOutcome.TraceId",
        "CallProblem.TraceId",
        "CardInfo.Origin",
        "CardPage.NextCursor",
        "ConfirmOutcome.TraceId",
        "DocumentInfo.Format",
        "DocumentInfo.Origin",
        "DocumentInfo.Step",
        "LearningGoalInfo.ExamType",
        "LearningGoalInfo.Kind",
        "LearningGoalInfo.Level",
        "LearningGoalInfo.OutputLanguage",
        "LearningGoalInfo.Status",
        "LegalVersions.PrivacyVersion",
        "LegalVersions.TermsVersion",
        "MasteryStanding.State",
        "PingOutcome.TraceId",
        "QuestionSource.Model",
        "QuestionSource.PromptVersion",
        "ResetOutcome.TraceId",
        "SectionSource.Format",
        "SignInOutcome.TraceId",
        "SummarySource.Origin",

        // typed by the user and only sent
        "EditedCard.Back",
        "EditedCard.Explanation",
        "EditedCard.Front",
        "NewCard.Back",
        "NewCard.Front",
        "EditedLearningGoal.ExamDate",
        "EditedLearningGoal.ExamType",
        "EditedLearningGoal.Goal",
        "EditedLearningGoal.Level",
        "EditedLearningGoal.Name",
        "EditedLearningGoal.OutputLanguage",
        "NewAccount.Email",
        "NewAccount.InviteCode",
        "NewAccount.Password",
        "NewAccount.Pseudonym",
        "NewLearningGoal.ExamDate",
        "NewLearningGoal.ExamType",
        "NewLearningGoal.Goal",
        "NewLearningGoal.Kind",
        "NewLearningGoal.Level",
        "NewLearningGoal.Name",
        "NewLearningGoal.OutputLanguage",
        "OutlineRequest.Goal",
        "OutlineRequest.Subject",
    ];

    public static IEnumerable<string> Violations(Assembly core) => Check(core.GetExportedTypes(), PlainText);

    public static IEnumerable<string> Check(IEnumerable<Type> types, IReadOnlySet<string> plain)
    {
        var fields = types.Where(type => type != typeof(MarkdownText)).SelectMany(TextFields).Order(StringComparer.Ordinal).ToList();
        return fields.Where(field => !plain.Contains(field))
            .Select(field => $"{field} is a string: MarkdownText if the AI writes Markdown into it, otherwise add it to PlainText")
            .Concat(plain.Except(fields).Order(StringComparer.Ordinal).Select(field => $"{field} is in PlainText but no text field"));
    }

    private static IEnumerable<string> TextFields(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => HoldsText(property.PropertyType))
            .Select(property => $"{type.Name.Split('`')[0]}.{property.Name}");

    // a string itself or anywhere inside a list, an array or a dictionary
    private static bool HoldsText(Type type) =>
        type == typeof(string)
        || (type.IsArray && HoldsText(type.GetElementType()!))
        || type.GetGenericArguments().Any(HoldsText);
}