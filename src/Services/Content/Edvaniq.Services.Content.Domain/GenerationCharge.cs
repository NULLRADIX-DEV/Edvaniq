using System.Globalization;

using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// One generation from its owner's day, only the user's deletion takes it
public sealed class GenerationCharge : IOwnedByUser
{
    private GenerationCharge(string ownerId, Guid documentId, Guid topicId, int round, DateOnly studyDay, DateTime chargedAt, bool forLesson)
    {
        OwnerId = ownerId;
        DocumentId = documentId;
        TopicId = topicId;
        Round = round;
        StudyDay = studyDay;
        ChargedAt = chargedAt;
        ForLesson = forLesson;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string OwnerId { get; private set; }

    // Guid.Empty for an outline, it has no document
    public Guid DocumentId { get; private set; }

    // Knowledge's topic, for an outline or a learning text its own id
    public Guid TopicId { get; private set; }

    // 0 for the pool or the first text, then one more each time
    public int Round { get; private set; }

    public DateOnly StudyDay { get; private set; }

    // UTC.
    public DateTime ChargedAt { get; private set; }

    // A learning text or its questions, they have a limit of their own within the day
    public bool ForLesson { get; private set; }

    public static GenerationCharge For(Document document, Guid topicId, DateTime now, int round = 0) =>
        new(document.OwnerId, document.Id, topicId, round, SharedKernel.StudyDay.Of(now), now, document.Origin == DocumentOrigin.Synthetic);

    public static GenerationCharge For(TopicOutline outline, DateTime now) =>
        new(outline.OwnerId, Guid.Empty, outline.Id, round: 0, SharedKernel.StudyDay.Of(now), now, forLesson: false);
}

// What the user reads when a document needs more generations than are left today (docs/service-internals.md).
public static class GenerationQuota
{
    public const int DefaultGenerationsPerDay = 20;

    // Leaves room for own material on a day with learning texts
    public const int DefaultLessonGenerationsPerDay = 15;

    // {0} topics, {1} "Thema" or "Themen", {2} "ist" or "sind", {3} generations left, {4} when the quota starts again.
    public const string TooManyReason =
        "Dein Tageskontingent an Generierungen reicht für dieses Dokument nicht: {0} {1}, frei {2} heute noch {3}. Es wird {4} zurückgesetzt.";

    // {0} when the quota starts again.
    public const string UsedUpReason = "Dein Tageskontingent an Generierungen ist aufgebraucht. Es wird {0} zurückgesetzt.";

    public static string TooMany(int topics, int left, DateTime now) =>
        string.Format(
            CultureInfo.InvariantCulture, TooManyReason, topics, topics == 1 ? "Thema" : "Themen", left == 1 ? "ist" : "sind", left, PageQuota.ResetText(now));

    public static string UsedUp(DateTime now) => string.Format(CultureInfo.InvariantCulture, UsedUpReason, PageQuota.ResetText(now));
}