using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Infrastructure;

internal sealed class AssessmentExport : ExportPlan
{
    public AssessmentExport()
    {
        Table<Question>("Fragen");
        Table<Attempt>("Gestellte Fragen und deine Antworten");
        Table<BlockQuiz>("Quizze zu Lernblöcken");
        Table<KnownTopic>("Themen, zu denen Fragen gehören");
        Table<TopicsSnapshot>("Letzter Stand der Themen je Lernziel");
        Table<ReportDecision>("Entscheidungen zu deinen Meldungen");
        Table<DeletedDocument>("Gelöschte Dokumente");

        AiText<Question>(nameof(Question.Text), nameof(Question.Options), nameof(Question.Explanation));
    }
}