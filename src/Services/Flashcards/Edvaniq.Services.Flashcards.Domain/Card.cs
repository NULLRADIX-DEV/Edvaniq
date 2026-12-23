using Edvaniq.BuildingBlocks.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Flashcards.Domain;

// A question on the front and its answer on the back, for one topic of one user.
public sealed class Card : IOwnedByUser
{
    // As long as the longest card Content generates.
    public const int FrontMaxLength = 500;

    public const int BackMaxLength = 1000;

    // As long as Assessment allows for a question.
    public const int ExplanationMaxLength = 4000;

    public const int ModelIdMaxLength = 200;

    public const int PromptVersionMaxLength = 50;

    private Card(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt, Guid? pairId)
    {
        Id = id;
        OwnerId = ownerId;
        TopicId = topicId;
        Front = front;
        Back = back;
        CreatedAt = createdAt;
        PairId = pairId;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    // Knowledge's id of the topic, only a reference.
    public Guid TopicId { get; private set; }

    public string Front { get; private set; }

    public string Back { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    // The same for the two directions of one card, null for a card with one direction.
    public Guid? PairId { get; private set; }

    public CardOrigin Origin { get; private set; }

    // Assessment's question of a mistake card, at most one card per user and question.
    public Guid? QuestionId { get; private set; }

    // Why the answer is right, null for a card without one.
    public string? Explanation { get; private set; }

    // Where Content made the text from, all null for a card the user wrote.
    public Guid? DocumentId { get; private set; }

    public Guid? SectionId { get; private set; }

    public string? ModelId { get; private set; }

    public string? PromptVersion { get; private set; }

    public CardSource? Source =>
        DocumentId is { } document && SectionId is { } section && ModelId is { } model && PromptVersion is { } prompt
            ? new CardSource(document, section, model, prompt)
            : null;

    // Never goes back, not even with the old text.
    public bool TextChanged { get; private set; }

    // Their own words, the team may neither read nor delete them.
    public bool WrittenByUser => Origin == CardOrigin.Own || TextChanged;

    // What FSRS remembers, all null until the first review.
    public double? Stability { get; private set; }

    public double? Difficulty { get; private set; }

    public DateOnly? LastReviewOn { get; private set; }

    // The study day it is due from. Null is a new card, due right away.
    public DateOnly? DueOn { get; private set; }

    // Never starts over, or an old number would hit a new review.
    public int ReviewCount { get; private set; }

    public int NextReviewNumber => ReviewCount + 1;

    // Set aside by the user until they take it up again.
    public bool Suspended { get; private set; }

    // Goes up with every change. Of two changes at once the later one looks again.
    public int Version { get; private set; }

    private CardMemory? Memory =>
        Stability is { } stability && Difficulty is { } difficulty && LastReviewOn is { } lastReview
            ? new CardMemory(stability, difficulty, lastReview)
            : null;

    // When the user flagged the card as wrong or inappropriate, UTC. It's paused from then on.
    public DateTime? FlaggedAt { get; private set; }

    // Why it was flagged, null if the user gave no reason.
    public ReportReason? ReportReason { get; private set; }

    // Only set by the old reports done, nothing writes it anymore.
    public DateTime? ReportHandledAt { get; private set; }

    public static Card Create(Guid id, string ownerId, Guid topicId, string front, string back, DateTime createdAt) =>
        new(id, ownerId, topicId, front, back, createdAt, null);

    // Content's itemId as the id keeps the same card from being stored twice.
    public static Card CreateGenerated(Guid id, string ownerId, Guid topicId, string front, string back, CardSource source, DateTime createdAt)
    {
        if (!IsValid(front, back, source.ModelId, source.PromptVersion))
        {
            throw new ArgumentException("The card is not valid, check it with IsValid first.");
        }

        return new(id, ownerId, topicId, front.Trim(), back.Trim(), createdAt, null)
        {
            Origin = CardOrigin.Generated,
            DocumentId = source.DocumentId,
            SectionId = source.SectionId,
            ModelId = source.ModelId,
            PromptVersion = source.PromptVersion,
        };
    }

    // A question answered wrong, a copy that never follows the question again.
    public static Card CreateMistake(
        string ownerId, Guid topicId, Guid questionId, string front, string back, string? explanation, CardSource source, DateTime createdAt)
    {
        var card = CreateGenerated(Guid.NewGuid(), ownerId, topicId, front, back, source, createdAt);
        card.Origin = CardOrigin.Mistake;
        card.QuestionId = questionId;
        card.Explanation = Trimmed(explanation);
        return card;
    }

    public static bool IsValid(string? front, string? back, string? modelId, string? promptVersion) =>
        Fits(front, FrontMaxLength) && Fits(back, BackMaxLength) && Fits(modelId, ModelIdMaxLength) && Fits(promptVersion, PromptVersionMaxLength);

    // Each direction is a card of its own and gets learned on its own.
    public static IReadOnlyList<Card> CreateBothDirections(string ownerId, Guid topicId, string front, string back, DateTime createdAt)
    {
        var pairId = Guid.NewGuid();
        return
        [
            new(Guid.NewGuid(), ownerId, topicId, front, back, createdAt, pairId),
            new(Guid.NewGuid(), ownerId, topicId, back, front, createdAt, pairId),
        ];
    }

    public void Review(CardRating rating, DateTime utcNow, DateOnly? examDate = null)
    {
        var today = StudyDay.Of(utcNow);
        var memory = Fsrs.Review(Memory, rating, today);
        (Stability, Difficulty, LastReviewOn) = (memory.Stability, memory.Difficulty, memory.LastReview);

        // Fsrs never goes below a day, but a forgotten card comes back today.
        DueOn = rating == CardRating.Again ? today : BeforeExam(today.AddDays(Fsrs.IntervalDays(memory)), today, examDate);
        ReviewCount++;
        Version++;
    }

    // From the day before the exam on there is no later day left, so the interval stays.
    private static DateOnly BeforeExam(DateOnly dueOn, DateOnly today, DateOnly? examDate) =>
        examDate?.AddDays(-1) is { } lastDay && lastDay > today && lastDay < dueOn ? lastDay : dueOn;

    // A typo looks like a new question, so every changed text starts over.
    public void ChangeText(string front, string back)
    {
        (front, back) = (front.Trim(), back.Trim());
        if (front == Front.Trim() && back == Back.Trim())
        {
            return;
        }

        (Front, Back) = (front, back);
        TextChanged = true;
        (Stability, Difficulty, LastReviewOn, DueOn) = (null, null, null, null);
        Version++;
    }

    // Question and answer stay the same, and so does the history. Empty removes it.
    public void ChangeExplanation(string? explanation)
    {
        var changed = Trimmed(explanation);
        if (changed != Explanation)
        {
            Explanation = changed;
            TextChanged = true;
            Version++;
        }
    }

    // The same question under another topic keeps its history.
    public void MoveTo(Guid topicId)
    {
        if (topicId != TopicId)
        {
            TopicId = topicId;
            Version++;
        }
    }

    public void SetSuspended(bool suspended)
    {
        if (suspended != Suspended)
        {
            Suspended = suspended;
            Version++;
        }
    }

    // Only the first flag counts, false if the card already has one.
    public bool Flag(DateTime now, ReportReason? reason = null, DateTime? releasedAt = null)
    {
        if (FlaggedAt is not null)
        {
            return false;
        }

        FlaggedAt = ReportTime.After(now, releasedAt);
        ReportReason = reason;
        Version++;
        return true;
    }

    // The history stays, and so does a pause the user set. They may flag it again.
    public void Release()
    {
        FlaggedAt = null;
        ReportReason = null;
        Version++;
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool Fits(string? value, int maxLength) => !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
}