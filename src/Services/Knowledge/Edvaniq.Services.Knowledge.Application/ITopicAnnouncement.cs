namespace Edvaniq.Services.Knowledge.Application;

// Across all users, for the operator's command only.
public interface ITopicAnnouncement
{
    // Sends the state of every learning goal with topics once more, for a service that started to listen later.
    Task<AnnouncementResult> AnnounceAllAsync(CancellationToken cancellationToken);
}

// Both count learning goals. LeftOut: their user is deleted.
public sealed record AnnouncementResult(int Announced, int LeftOut);