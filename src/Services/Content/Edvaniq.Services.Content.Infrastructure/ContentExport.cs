using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Infrastructure;

internal sealed class ContentExport : ExportPlan
{
    public ContentExport()
    {
        Table<Document>("Dokumente");
        Table<StoredFile>("Hochgeladene Dateien");
        Table<DocumentPage>("Seiten der Dokumente");
        Table<Section>("Abschnitte der Dokumente");
        Table<TopicSummary>("Zusammenfassungen");
        Table<TopicSummarySection>("Abschnitte hinter den Zusammenfassungen");
        Table<CardRequest>("Angeforderte Karten je Thema");
        Table<CardRequestSection>("Abschnitte hinter den angeforderten Karten");
        Table<TopicOutline>("Themenvorschläge der KI");
        Table<Lesson>("Lerntexte zu deinen Themen");
        Table<QuestionPool>("Fragenpools je Thema");
        Table<PoolMaterial>("Abschnitte hinter den Fragenpools");
        Table<PoolQuestion>("Texte der Fragen in den Pools");
        Table<AiAttempt>("Aufrufe der KI für dein Material");
        Table<AiAnswer>("Antworten der KI zu deinem Material");
        Table<PageCharge>("Verbrauchte Seiten pro Tag");
        Table<GenerationCharge>("Verbrauchte Fragenrunden pro Tag");
        Table<ReportDecision>("Entscheidungen zu deinen Meldungen");
        Table<DemoGoal>("Demo-Lernziel");
        Table<DeletedLearningGoal>("Gelöschte Lernziele");

        AiTextWhere<Document>(document => document.Origin == DocumentOrigin.Synthetic, nameof(Document.Text));
        AiText<TopicSummary>(nameof(TopicSummary.Text));
        AiText<TopicOutline>(nameof(TopicOutline.TopicsJson), nameof(TopicOutline.AreasJson));
        AiText<PoolQuestion>(nameof(PoolQuestion.Text));
        AiText<AiAnswer>(nameof(AiAnswer.Answer));
        NoAiText<Lesson>("the names the user confirmed, the text itself is in Document");
        NoAiText<AiAttempt>("only model, time and cost of a call");

        LeaveOut<AiUsageDay>("AI cost as daily sums without the user");
        LeaveOut<AiSwitch>("the operator's stop and budget for the AI, one row without a user");
        LeaveOut<AiProviderCheck>("the state of the AI provider, one row without a user");
        LeaveOutColumn<Document>(nameof(Document.ContentHash), "computed from the text or file, which are in the export");
        LeaveOutColumn<TopicOutline>(nameof(TopicOutline.InputHash), "only finds the same input again, says nothing itself");
    }
}