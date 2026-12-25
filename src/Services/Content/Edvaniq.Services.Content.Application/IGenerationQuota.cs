using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The daily quota of generations a user may have (Domain.GenerationQuota). The Api asks before it takes a new job, the
// worker charges every topic once, in the save of its question pool.
public interface IGenerationQuota
{
    Task<GenerationQuotaState> StateOfAsync(string ownerId, CancellationToken cancellationToken);

    // The part of the day learning texts may take, their questions included
    Task<GenerationQuotaState> StateOfLessonsAsync(string ownerId, CancellationToken cancellationToken);

    // Adds the charge to the open unit of work, the caller saves it with the pool.
    void Charge(Document document, Guid topicId, int round = 0);

    // The highest charged round by topic. Read it before the pools, else two workers can charge the same job twice
    Task<IReadOnlyDictionary<Guid, int>> LastRoundsAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    // One generation for an outline, once the AI has answered
    void Charge(TopicOutline outline);
}

// ResetsAt is the next 04:00 in Berlin, in UTC.
public sealed record GenerationQuotaState(int GenerationsPerDay, int Used, DateTime ResetsAt)
{
    public int Left => Math.Max(0, GenerationsPerDay - Used);

    // A document with more topics than a whole day allows would never fit. It may go on a day nothing was used yet and
    // takes the whole day then.
    public bool Allows(int generations) => generations <= Left || (generations > GenerationsPerDay && Used == 0);

    // Reserved is what started learning texts still need for their questions
    public bool Allows(int generations, int reserved) => reserved == 0 ? Allows(generations) : generations + reserved <= Left;
}

// Content:GenerationsPerDay, how many generations one user may have per study day.
public sealed class GenerationQuotaOptions
{
    public int GenerationsPerDay { get; set; } = GenerationQuota.DefaultGenerationsPerDay;

    // Content:LessonGenerationsPerDay, how many of them learning texts may take
    public int LessonGenerationsPerDay { get; set; } = GenerationQuota.DefaultLessonGenerationsPerDay;
}