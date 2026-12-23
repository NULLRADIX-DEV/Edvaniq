using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class FlashcardsDbContext(DbContextOptions<FlashcardsDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<Card> Cards => Set<Card>();

    public DbSet<Answer> Answers => Set<Answer>();

    public DbSet<KnownTopic> KnownTopics => Set<KnownTopic>();

    public DbSet<TopicsSnapshot> TopicsSnapshots => Set<TopicsSnapshot>();

    // Own cards that may be learned. A flagged one pauses, and one without a known, shown topic.
    public IQueryable<Card> LearnableCards =>
        Cards.Where(card => card.FlaggedAt == null && KnownTopics.Any(topic => topic.TopicId == card.TopicId && !topic.Hidden));

    // New cards and those whose day has come.
    public IQueryable<Card> DueCards(DateOnly studyDay) =>
        LearnableCards.Where(card => card.DueOn == null || card.DueOn <= studyDay);

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var card = modelBuilder.Entity<Card>();
        card.Property(entry => entry.Id).ValueGeneratedNever();
        card.Property(entry => entry.Front).HasMaxLength(Card.FrontMaxLength);
        card.Property(entry => entry.Back).HasMaxLength(Card.BackMaxLength);

        // Two flags at once: the later one updates no row and sends no second ItemFlagged.
        card.Property(entry => entry.FlaggedAt).IsConcurrencyToken();
        card.Property(entry => entry.ReportReason).HasConversion<string>().HasMaxLength(16);
        card.HasIndex(entry => new { entry.OwnerId, entry.TopicId });
        card.HasIndex(entry => new { entry.OwnerId, entry.DueOn });

        // Two reviews at once: the later one updates no row and gets the stored answer.
        card.Property(entry => entry.ReviewCount).IsConcurrencyToken();

        var answer = modelBuilder.Entity<Answer>();
        answer.Property(entry => entry.Id).ValueGeneratedNever();
        answer.HasIndex(entry => new { entry.CardId, entry.Number }).IsUnique();
        answer.HasIndex(entry => entry.AnsweredAt);
        answer.HasOne<Card>().WithMany().HasForeignKey(entry => entry.CardId).OnDelete(DeleteBehavior.Cascade);

        var topic = modelBuilder.Entity<KnownTopic>();
        topic.HasKey(entry => entry.TopicId);
        topic.Property(entry => entry.TopicId).ValueGeneratedNever();
        topic.Property(entry => entry.AsOf).IsConcurrencyToken();
        topic.HasIndex(entry => new { entry.OwnerId, entry.LearningGoalId });

        var snapshot = modelBuilder.Entity<TopicsSnapshot>();
        snapshot.HasKey(entry => new { entry.OwnerId, entry.LearningGoalId });
        snapshot.Property(entry => entry.ChangedAt).IsConcurrencyToken();
    }
}