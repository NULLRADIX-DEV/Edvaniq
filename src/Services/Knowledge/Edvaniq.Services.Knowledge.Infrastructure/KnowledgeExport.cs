using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Knowledge.Domain;

namespace Edvaniq.Services.Knowledge.Infrastructure;

internal sealed class KnowledgeExport : ExportPlan
{
    public KnowledgeExport()
    {
        Table<Topic>("Themen");
        Table<TopicSection>("Abschnitte zu den Themen");
        Table<KeyTerm>("Schlüsselbegriffe");
        Table<TopicSet>("Stand der Themen je Lernziel");
        Table<DeletedDocument>("Gelöschte Dokumente");
        Table<DeletedLearningGoal>("Gelöschte Lernziele");
    }
}