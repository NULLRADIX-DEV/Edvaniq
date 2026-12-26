using Edvaniq.BuildingBlocks.Domain;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.EventFlowTests;

// Everything a user learned so far happened a day earlier, the services have no clock to turn.
internal static class DayBefore
{
    public static void Move(FlowServices services, string user)
    {
        services.QueryPlanning(db => MoveBlocks(db, user));
        services.QueryPlanning(db => MoveDates(db, user));
        services.QueryLearningEngine(db => MoveDates(db, user));
        services.QueryAssessment(db => MoveDates(db, user));
        services.QueryFlashcards(db => MoveDates(db, user));
    }

    // every date of every table with an owner, new columns come along by themselves
    private static int MoveDates(DbContext db, string user)
    {
        var moved = 0;
        foreach (var entity in db.Model.GetEntityTypes().Where(entity => typeof(IOwnedByUser).IsAssignableFrom(entity.ClrType)))
        {
            var dates = entity.GetProperties()
                .Where(property => (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) is var type
                    && (type == typeof(DateTime) || type == typeof(DateOnly)))
                .Select(property => $"`{property.GetColumnName()}` = `{property.GetColumnName()}` - INTERVAL 1 DAY")
                .ToList();
            if (dates.Count > 0)
            {
                var owner = entity.FindProperty(nameof(IOwnedByUser.OwnerId))!.GetColumnName();
                var sql = $"UPDATE `{entity.GetTableName()}` SET {string.Join(", ", dates)} WHERE `{owner}` = {{0}}";
                moved += db.Database.ExecuteSqlRaw(sql, user);
            }
        }

        return moved;
    }

    // the id of a block holds its day, the old one would come up again today
    private static int MoveBlocks(DbContext db, string user)
    {
        var done = db.Set<DoneBlock>().IgnoreQueryFilters().AsNoTracking().Where(block => block.OwnerId == user).ToList();
        foreach (var block in done)
        {
            Guid IdOn(DateOnly day, int occurrence) => DayBlocks.IdFor(user, block.LearningGoalId, day, block.TopicId, block.Kind, occurrence);
            var occurrence = Enumerable.Range(0, 10).First(number => IdOn(block.StudyDay, number) == block.Id);
            var moved = IdOn(block.StudyDay.AddDays(-1), occurrence);
            db.Set<DoneBlock>().IgnoreQueryFilters().Where(entry => entry.Id == block.Id)
                .ExecuteUpdate(update => update.SetProperty(entry => entry.Id, moved));
            db.Set<Session>().IgnoreQueryFilters().Where(entry => entry.BlockId == block.Id)
                .ExecuteUpdate(update => update.SetProperty(entry => entry.BlockId, moved));
        }

        return done.Count;
    }
}