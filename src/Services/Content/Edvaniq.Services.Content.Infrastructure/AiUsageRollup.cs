using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure;

// one UTC day per save, a racing run fails on the delete and rolls back whole
public sealed class AiUsageRollup(IServiceScopeFactory scopes, TimeProvider time, ILogger<AiUsageRollup> logger) : BackgroundService
{
    public const int KeepDays = 14;

    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    await FoldAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    ContentLog.AiUsageFoldFailed(logger, exception, Interval);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public DateTime Cutoff => time.GetUtcNow().UtcDateTime.Date.AddDays(-KeepDays);

    public async Task<int> FoldAsync(CancellationToken cancellationToken)
    {
        var cutoff = DateTime.SpecifyKind(Cutoff, DateTimeKind.Utc);
        var folded = 0;
        while (true)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var attempts = db.AiAttempts.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
            var oldest = await attempts.Where(attempt => attempt.CalledAt < cutoff)
                .OrderBy(attempt => attempt.CalledAt)
                .Select(attempt => (DateTime?)attempt.CalledAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (oldest is not { } first)
            {
                return folded;
            }

            var day = DateTime.SpecifyKind(first.Date, DateTimeKind.Utc);
            var next = day.AddDays(1);
            var ofDay = await attempts.Where(attempt => attempt.CalledAt >= day && attempt.CalledAt < next).ToListAsync(cancellationToken);
            AiUsageArchive.AddToDays(db, ofDay);
            db.AiAttempts.RemoveRange(ofDay);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // another run or a user deletion got these rows first
                ContentLog.AiUsageFoldRaced(logger, day);
                return folded;
            }

            ContentLog.AiUsageFolded(logger, day, ofDay.Count);
            folded++;
        }
    }
}