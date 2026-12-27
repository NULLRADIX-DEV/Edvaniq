using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Infrastructure;

internal sealed class PlanningExport : ExportPlan
{
    public PlanningExport()
    {
        Table<LearningGoal>("Lernziele");
        Table<DailyBudgetSetting>("Lernzeit pro Tag");
        Table<Session>("Lernsessions");
        Table<Review>("Wiederholungen in Lernsessions");
        Table<DoneBlock>("Erledigte Lernblöcke");
        Table<PlannedBlock>("Geplante Lernblöcke");
        Table<PlanMemory>("Stand der Planung");
        Table<KnownTopic>("Themen im Lernplan");
        Table<TopicsSnapshot>("Letzter Stand der Themen je Lernziel");
        Table<DeletedLearningGoal>("Gelöschte Lernziele");
        Table<DefaultGoalDeletions>("Zähler für das Standard-Lernziel");
        Table<ExampleItem>("Beispieleinträge");

        LeaveOut<PingRecord>("the ping of the walking skeleton, written without a user");
        LeaveOut<OwnerlessGoalDeletion>("a goal deleted before a restore, nobody knows whose");
    }
}