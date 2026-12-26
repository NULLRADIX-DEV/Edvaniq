using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

internal sealed class LearningEngineExport : ExportPlan
{
    public LearningEngineExport()
    {
        Table<LearningRecord>("Lernnachweise aus deinen Antworten");
        Table<MasteryCarry>("Lernstand aus älteren Antworten");
        Table<TopicIntroduction>("Eingeführte Themen");
        Table<SelfAssessment>("Selbsteinschätzungen");
        Table<FlaggedItem>("Gemeldete Fragen und Karten");
        Table<KnownTopic>("Themen, zu denen ein Lernstand gehört");
        Table<TopicsSnapshot>("Letzter Stand der Themen je Lernziel");
        Table<DeletedTopic>("Gelöschte Themen");
    }
}