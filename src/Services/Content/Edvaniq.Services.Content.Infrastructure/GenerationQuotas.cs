using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.SharedKernel;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Content.Infrastructure;

// Runs in the Api under the user and in the worker without one, so the query names the owner itself.
internal sealed class GenerationQuotas(ContentDbContext db, TimeProvider time, IOptions<GenerationQuotaOptions> options) : IGenerationQuota
{
    public Task<GenerationQuotaState> StateOfAsync(string ownerId, CancellationToken cancellationToken) =>
        StateAsync(ownerId, options.Value.GenerationsPerDay, onlyLessons: false, cancellationToken);

    public Task<GenerationQuotaState> StateOfLessonsAsync(string ownerId, CancellationToken cancellationToken) =>
        StateAsync(ownerId, options.Value.LessonGenerationsPerDay, onlyLessons: true, cancellationToken);

    private async Task<GenerationQuotaState> StateAsync(string ownerId, int perDay, bool onlyLessons, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var today = StudyDay.Of(now);
        var used = await db.GenerationCharges.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .CountAsync(charge => charge.OwnerId == ownerId && charge.StudyDay == today && (!onlyLessons || charge.ForLesson), cancellationToken);
        return new GenerationQuotaState(perDay, used, StudyDay.NextStartUtc(now));
    }

    public void Charge(Document document, Guid topicId, int round = 0) =>
        db.GenerationCharges.Add(GenerationCharge.For(document, topicId, time.GetUtcNow().UtcDateTime, round));

    public async Task<IReadOnlyDictionary<Guid, int>> LastRoundsAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
        await db.GenerationCharges.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(charge => topicIds.Contains(charge.TopicId))
            .GroupBy(charge => charge.TopicId)
            .Select(charges => new { TopicId = charges.Key, Last = charges.Max(charge => charge.Round) })
            .ToDictionaryAsync(item => item.TopicId, item => item.Last, cancellationToken);

    public void Charge(TopicOutline outline) =>
        db.GenerationCharges.Add(GenerationCharge.For(outline, time.GetUtcNow().UtcDateTime));
}