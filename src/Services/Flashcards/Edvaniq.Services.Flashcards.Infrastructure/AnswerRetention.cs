using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Flashcards.Infrastructure;

public sealed class AnswerRetentionOptions
{
    public const string Section = "AnswerRetention";

    public int Days { get; set; } = Answer.RetentionDays;

    // Rows deleted per statement.
    public int BatchSize { get; set; } = 500;
}

// Deletes old answers. The card keeps its schedule, LearningEngine the learning record.
public sealed class AnswerRetention(
    IServiceScopeFactory scopes,
    IOptions<AnswerRetentionOptions> options,
    TimeProvider time,
    ILogger<AnswerRetention> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, time, stoppingToken);
            while (true)
            {
                try
                {
                    AnswerRetentionLog.Deleted(logger, RunOnce(stoppingToken));
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    AnswerRetentionLog.Failed(logger, exception);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Synchronous, MySql.Data's OpenAsync can hang forever.
    public int RunOnce(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-settings.Days);
        var deleted = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            using var scope = scopes.CreateScope();
            var answers = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().Answers
                .IgnoreQueryFilters([ServiceDbContext.OwnerFilter]);
            var ids = answers
                .Where(answer => answer.AnsweredAt < cutoff)
                .OrderBy(answer => answer.AnsweredAt)
                .Select(answer => answer.Id)
                .Take(settings.BatchSize)
                .ToList();
            if (ids.Count == 0)
            {
                break;
            }

            deleted += answers.Where(answer => ids.Contains(answer.Id)).ExecuteDelete();
        }

        return deleted;
    }
}

internal static partial class AnswerRetentionLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Retention deleted {Answers} expired answers")]
    public static partial void Deleted(ILogger logger, int answers);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention of answers failed")]
    public static partial void Failed(ILogger logger, Exception exception);
}