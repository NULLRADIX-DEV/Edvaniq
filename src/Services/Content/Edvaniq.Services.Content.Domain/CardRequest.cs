using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Content.Domain;

// One row per topic. Flashcards has the cards, this only keeps a short hash of every front.
public sealed class CardRequest : IOwnedByUser
{
    public const int KeyLength = QuestionPool.KeyLength;

    // The oldest keys make room, Flashcards still knows those cards
    public const int MaxKeys = 200;

    public const int KeysMaxLength = MaxKeys * (KeyLength + 1);

    // Flashcards usually has new cards within a second, after this nobody waits any more
    public static readonly TimeSpan DeliveryTime = TimeSpan.FromSeconds(30);

    public const string NoMaterial = "Zu diesem Thema gibt es noch kein Material, aus dem Karten entstehen können.";

    public const string Unusable = "Die KI hat keine brauchbaren Karten geliefert. Versuch es noch einmal.";

    public const string Inappropriate =
        "Die Karten der KI eignen sich nicht zum Lernen und wurden nicht gespeichert. Du kannst zu diesem Thema eigene Karten anlegen.";

    // Never generated blind, else the same cards come twice
    public const string KnownCardsUnavailable = "Deine vorhandenen Karten ließen sich gerade nicht abgleichen. Versuch es gleich noch einmal.";

    private readonly List<CardRequestSection> sections = [];

    private CardRequest(string ownerId, Guid topicId, DateTime requestedAt)
    {
        OwnerId = ownerId;
        TopicId = topicId;
        RequestedAt = requestedAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string OwnerId { get; private set; }

    public Guid TopicId { get; private set; }

    // Null for documents from before learning goals
    public Guid? LearningGoalId { get; private set; }

    public CardRequestStatus Status { get; private set; } = CardRequestStatus.Pending;

    // A concurrency token, of two clicks at once only one starts a round
    public int Round { get; private set; } = 1;

    public DateTime RequestedAt { get; private set; }

    public DateTime? ReadyAt { get; private set; }

    // 0 if the material gave nothing new
    public int? NewCards { get; private set; }

    // Oldest first, separated by spaces
    public string? SentKeys { get; private set; }

    // Goes to the user as it is
    public FailureCode? FailureCode { get; private set; }

    public string? FailureReason { get; private set; }

    // An outage between the answer and its check never costs a second generation
    public bool Charged { get; private set; }

    public int Outages { get; private set; }

    public DateTime? NextAttemptAt { get; private set; }

    public IReadOnlyList<CardRequestSection> Sections => sections;

    public static CardRequest Create(
        string ownerId, Guid topicId, Guid? learningGoalId, IReadOnlyList<(Guid DocumentId, Guid SectionId)> material, DateTime now)
    {
        var request = new CardRequest(ownerId, topicId, now);
        request.Take(learningGoalId, material);
        return request;
    }

    // False while a round is running
    public bool StartAgain(Guid? learningGoalId, IReadOnlyList<(Guid DocumentId, Guid SectionId)> material, DateTime now)
    {
        if (Status == CardRequestStatus.Pending)
        {
            return false;
        }

        Take(learningGoalId, material);
        Status = CardRequestStatus.Pending;
        Round++;
        Charged = false;
        RequestedAt = now;
        FailureCode = null;
        FailureReason = null;
        ClearOutages();
        return true;
    }

    public IReadOnlyList<string> Keys => SentKeys?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    // The last round's cards are still on their way to Flashcards
    public bool AwaitsDelivery(IReadOnlySet<string> arrived, DateTime now) =>
        NewCards > 0 && now - ReadyAt < DeliveryTime && !Keys.TakeLast(NewCards.Value).All(arrived.Contains);

    public void Finish(IReadOnlyCollection<string> keys, DateTime now)
    {
        if (Status != CardRequestStatus.Pending)
        {
            throw new InvalidOperationException($"Card request {Id} is {Status}, only a pending one can finish.");
        }

        if (keys.Any(key => key.Length != KeyLength || key.Contains(' ', StringComparison.Ordinal)))
        {
            throw new ArgumentException($"A key has {KeyLength} characters and no space.", nameof(keys));
        }

        SentKeys = string.Join(' ', Keys.Concat(keys).TakeLast(MaxKeys)) is { Length: > 0 } all ? all : null;
        NewCards = keys.Count;
        Status = CardRequestStatus.Ready;
        ReadyAt = now;
        ClearOutages();
    }

    public void Fail(DocumentFailure failure)
    {
        Status = CardRequestStatus.Failed;
        FailureCode = failure.Code;
        FailureReason = failure.Text[..Math.Min(failure.Text.Length, Document.FailureReasonMaxLength)];
        ClearOutages();
    }

    // False once the delays are used up
    public bool Postpone(DateTime now, IReadOnlyList<TimeSpan> delays, TimeSpan? retryAfter = null)
    {
        if (Outages >= delays.Count)
        {
            return false;
        }

        var delay = delays[Outages];
        if (retryAfter > delay)
        {
            delay = retryAfter < Document.MaxOutageDelay ? retryAfter.Value : Document.MaxOutageDelay;
        }

        Outages++;
        NextAttemptAt = now + delay;
        return true;
    }

    public void MarkCharged() => Charged = true;

    // Waiting for the last cards is no outage
    public void WaitUntil(DateTime then) => NextAttemptAt = then;

    private void Take(Guid? learningGoalId, IReadOnlyList<(Guid DocumentId, Guid SectionId)> material)
    {
        if (material.Count == 0)
        {
            throw new ArgumentException("Cards need material.", nameof(material));
        }

        LearningGoalId = learningGoalId;
        sections.Clear();
        sections.AddRange(material.Select((item, position) => new CardRequestSection(Id, OwnerId, item.DocumentId, item.SectionId, position)));
    }

    private void ClearOutages()
    {
        Outages = 0;
        NextAttemptAt = null;
    }
}

public sealed class CardRequestSection : IOwnedByUser
{
    internal CardRequestSection(Guid requestId, string ownerId, Guid documentId, Guid sectionId, int position)
    {
        RequestId = requestId;
        OwnerId = ownerId;
        DocumentId = documentId;
        SectionId = sectionId;
        Position = position;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid RequestId { get; private set; }

    public string OwnerId { get; private set; }

    public Guid DocumentId { get; private set; }

    public Guid SectionId { get; private set; }

    public int Position { get; private set; }
}

public enum CardRequestStatus
{
    Pending,
    Ready,
    Failed,
}