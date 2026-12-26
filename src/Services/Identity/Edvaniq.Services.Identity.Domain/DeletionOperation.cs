namespace Edvaniq.Services.Identity.Domain;

// A deleted account and who has confirmed it (docs/decisions/deletion.md#bestätigung).
public sealed class DeletionOperation
{
    public const int UserIdLength = 36;

    public const int HashLength = 64;

    public static readonly TimeSpan FirstRepeatAfter = TimeSpan.FromHours(1);

    public static readonly TimeSpan RepeatEvery = TimeSpan.FromHours(6);

    public static readonly TimeSpan OverdueAfter = TimeSpan.FromHours(24);

    private readonly List<DeletionConfirmation> confirmations = [];

    private DeletionOperation(string? userId, string userHash, DateTime requestedAt, DeletionTrigger? trigger)
    {
        Trigger = trigger;
        UserId = userId;
        UserHash = userHash;
        RequestedAt = requestedAt;
        LastSentAt = requestedAt;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    // Only while the operation is open, a repeat needs it.
    public string? UserId { get; private set; }

    // Stays after the end, a restored backup is checked against it (#546).
    public string UserHash { get; private set; }

    // UTC, like every time here.
    public DateTime RequestedAt { get; private set; }

    // Null for a deletion from before this was kept
    public DeletionTrigger? Trigger { get; private set; }

    public DateTime LastSentAt { get; private set; }

    public int Repeats { get; private set; }

    public DateTime? CompletedAt { get; private set; }

    public IReadOnlyList<DeletionConfirmation> Confirmations => confirmations;

    public static DeletionOperation Start(string userId, string userHash, DateTime now, DeletionTrigger trigger, IEnumerable<string> services)
    {
        var operation = new DeletionOperation(userId, userHash, now, trigger);
        operation.confirmations.AddRange(services.Select(service => new DeletionConfirmation(operation.Id, service)));
        return operation;
    }

    // The first confirmation of a service counts, another one changes nothing.
    public void Confirm(string service, DateTime now)
    {
        confirmations.FirstOrDefault(confirmation => confirmation.Service == service)?.Confirm(now);
        if (CompletedAt is null && confirmations.All(confirmation => confirmation.ConfirmedAt is not null))
        {
            CompletedAt = now;
            UserId = null;
        }
    }

    // True if UserDeleted has to go out again now.
    public bool RepeatIfDue(DateTime now)
    {
        if (CompletedAt is not null || now < LastSentAt + (Repeats == 0 ? FirstRepeatAfter : RepeatEvery))
        {
            return false;
        }

        LastSentAt = now;
        Repeats++;
        return true;
    }

    public bool IsOverdue(DateTime now) => CompletedAt is null && now >= RequestedAt + OverdueAfter;
}

// Stored by name
public enum DeletionTrigger
{
    User,

    Operator,

    // Unused or never approved for too long
    Retention,
}

// The state of one service in it, open without a time.
public sealed class DeletionConfirmation
{
    public const int ServiceMaxLength = 32;

    internal DeletionConfirmation(Guid operationId, string service)
    {
        OperationId = operationId;
        Service = service;
    }

    public Guid OperationId { get; private set; }

    public string Service { get; private set; }

    // UTC.
    public DateTime? ConfirmedAt { get; private set; }

    internal void Confirm(DateTime now) => ConfirmedAt ??= now;
}