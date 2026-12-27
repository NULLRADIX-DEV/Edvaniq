using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Planning.Infrastructure;

// a context of its own, a lost save must not touch what the request is about to store
internal sealed class KeptPlans(DbContextOptions<PlanningDbContext> options, ICurrentUser currentUser) : IKeptPlans
{
    private const int DuplicateKey = 1062;
    private const int LockWaitTimeout = 1205;
    private const int Deadlock = 1213;

    public async Task<KeptPlan> ReadAsync(string ownerId, DateOnly studyDay, CancellationToken cancellationToken)
    {
        await using var db = new PlanningDbContext(options, currentUser);
        if (await Memories(db, ownerId).AsNoTracking().FirstOrDefaultAsync(cancellationToken) is not { } memory)
        {
            return KeptPlan.None;
        }

        // blocks newer than the memory don't matter, storing on this version fails then
        var blocks = await BlocksOn(db, ownerId, [.. memory.Days.Select(day => day.StudyDay)]).AsNoTracking().ToListAsync(cancellationToken);
        var days = memory.Days.Where(day => day.StudyDay >= studyDay);
        var past = memory.Days.Select(day => day.StudyDay).Where(day => day < studyDay).ToList();
        var learned = past.Count == 0 ? [] : await SessionDaysAsync(db, ownerId, past, cancellationToken);
        return new KeptPlan(
            memory.Version,
            memory.Goals,
            [
                .. days.Select(day => new KeptDay(
                    day.StudyDay,
                    day.FreeMinutes,
                    [.. blocks.Where(block => block.StudyDay == day.StudyDay).OrderBy(block => block.Position).ThenBy(block => block.Id).Select(block => block.Kept)])),
            ])
        {
            Past =
            [
                .. past.Select(day => new PastDay(
                    day, blocks.Where(block => block.StudyDay == day).Select(block => block.LearningGoalId).ToHashSet(), learned.Contains(day))),
            ],
        };
    }

    public async Task<bool> TryStoreAsync(string ownerId, KeptPlan plan, CancellationToken cancellationToken)
    {
        await using var db = new PlanningDbContext(options, currentUser);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var memory = await Memories(db, ownerId).FirstOrDefaultAsync(cancellationToken);
            if ((memory?.Version ?? 0) != plan.Version)
            {
                return false;
            }

            if (memory is null)
            {
                db.PlanMemories.Add(PlanMemory.Create(ownerId, plan));
            }
            else
            {
                memory.Update(plan);
            }

            // first on its own, whoever gets this row may change the blocks
            await db.SaveChangesAsync(cancellationToken);

            var stored = (await BlocksOn(db, ownerId, [.. plan.Days.Select(day => day.StudyDay)]).ToListAsync(cancellationToken))
                .ToDictionary(block => block.Id);
            foreach (var day in plan.Days)
            {
                for (var position = 0; position < day.Blocks.Count; position++)
                {
                    var block = day.Blocks[position];
                    if (stored.Remove(block.Id, out var known))
                    {
                        known.Update(block, position);
                    }
                    else
                    {
                        db.PlannedBlocks.Add(PlannedBlock.Create(ownerId, day.StudyDay, block, position));
                    }
                }
            }

            db.PlannedBlocks.RemoveRange(stored.Values);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (IsLost(exception))
        {
            return false;
        }
    }

    private static bool IsLost(Exception exception) =>
        exception is DbUpdateConcurrencyException
        || (exception as MySqlException ?? exception.InnerException as MySqlException) is { Number: DuplicateKey or LockWaitTimeout or Deadlock };

    private static IQueryable<PlanMemory> Memories(PlanningDbContext db, string ownerId) =>
        db.PlanMemories.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(memory => memory.OwnerId == ownerId);

    // aborted ones and bonus reviews count too
    private static Task<List<DateOnly>> SessionDaysAsync(PlanningDbContext db, string ownerId, List<DateOnly> days, CancellationToken cancellationToken) =>
        db.Sessions.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(session => session.OwnerId == ownerId && days.Contains(session.StudyDay))
            .Select(session => session.StudyDay)
            .Distinct()
            .ToListAsync(cancellationToken);

    private static IQueryable<PlannedBlock> BlocksOn(PlanningDbContext db, string ownerId, List<DateOnly> days) =>
        db.PlannedBlocks.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).Where(block => block.OwnerId == ownerId && days.Contains(block.StudyDay));
}