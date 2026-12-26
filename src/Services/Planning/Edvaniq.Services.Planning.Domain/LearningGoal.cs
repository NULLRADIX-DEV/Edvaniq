using System.Security.Cryptography;
using System.Text;

using Edvaniq.BuildingBlocks.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// What a user learns towards (docs/spec/glossary.md#lernziel). Every user has a default goal without fields, so Content
// has somewhere to put a text before the user created a goal. The first goal the user creates takes over the default
// goal's id, so everything that already points at it now belongs to that goal. The fields are null only on a default
// goal nobody has taken over yet.
public sealed class LearningGoal : IOwnedByUser
{
    private LearningGoal(Guid id, string ownerId, DateTime createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    public LearningGoalKind? Kind { get; private set; }

    public string? Name { get; private set; }

    public ExamType? ExamType { get; private set; }

    public DateOnly? ExamDate { get; private set; }

    public LearningLevel? Level { get; private set; }

    public string? OutputLanguage { get; private set; }

    public string? Goal { get; private set; }

    // UTC, the last change by the user (#516), null until there was one. The replanning with a notice (#380, #524) goes by
    // it: a plan worked out before this time was made with other inputs.
    public DateTime? UpdatedAt { get; private set; }

    // The exam date the user ended the goal for. Any other date opens it again.
    public DateOnly? CompletedExamDate { get; private set; }

    public bool IsCompleted => ExamDate is not null && CompletedExamDate == ExamDate;

    // An edit names the state it started from by this time (#517).
    public DateTime ChangedAt => UpdatedAt ?? CreatedAt;

    public static LearningGoal CreateDefault(string ownerId, DateTime createdAt, int deletions = 0) =>
        new(DefaultIdFor(ownerId, deletions), ownerId, createdAt);

    public static LearningGoal Create(Guid id, string ownerId, LearningGoalFields fields, DateTime createdAt)
    {
        var goal = new LearningGoal(id, ownerId, createdAt);
        goal.Kind = fields.Kind;
        goal.Name = fields.Name;
        goal.ExamType = fields.ExamType;
        goal.ExamDate = fields.ExamDate;
        goal.Level = fields.Level;
        goal.OutputLanguage = fields.OutputLanguage;
        goal.Goal = fields.Goal;
        return goal;
    }

    // Everything the user entered except the kind, which stays what it was (#516). Fields of another kind are a bug of
    // the caller: Parse them with this goal's kind.
    public void Update(LearningGoalFields fields, DateTime updatedAt)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (Kind is null)
        {
            throw new InvalidOperationException("A default goal nobody took over has nothing to change.");
        }

        if (fields.Kind != Kind)
        {
            throw new ArgumentException("The kind of a learning goal can't change.", nameof(fields));
        }

        Name = fields.Name;
        ExamType = fields.ExamType;
        ExamDate = fields.ExamDate;
        Level = fields.Level;
        OutputLanguage = fields.OutputLanguage;
        Goal = fields.Goal;

        UpdatedAt = AsStored(updatedAt);
    }

    // On the exam day itself nothing needs a decision yet
    public LearningGoalStatus StatusAt(DateTime utcNow) =>
        IsCompleted ? LearningGoalStatus.Completed
        : ExamDate < StudyDay.Of(utcNow) ? LearningGoalStatus.NeedsDecision
        : LearningGoalStatus.Active;

    // False while there is no exam behind the user. Doing it again changes nothing.
    public bool Complete(DateTime utcNow)
    {
        if (StatusAt(utcNow) == LearningGoalStatus.NeedsDecision)
        {
            CompletedExamDate = ExamDate;
            UpdatedAt = AsStored(utcNow);
        }

        return IsCompleted;
    }

    // A name-based UUID (RFC 9562, version 8) from the user id, so two requests at once insert the same key and only one
    // of them gets through. Anyone who knows the user id can work it out, so it must never guard anything: who sees a
    // goal is up to the owner filter alone.
    // Every deletion gives the user a new one, see DefaultGoalDeletions.
    public static Guid DefaultIdFor(string ownerId, int deletions = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        ArgumentOutOfRangeException.ThrowIfNegative(deletions);
        var kind = deletions == 0 ? "default-learning-goal" : $"default-learning-goal-{deletions}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"edvaniq:{kind}:{ownerId}"));
        var bytes = hash.AsSpan(0, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    // Whole microseconds, as the database keeps them
    private static DateTime AsStored(DateTime time) => time.AddTicks(-(time.Ticks % 10));
}