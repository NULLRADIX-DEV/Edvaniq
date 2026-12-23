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

    public DbSet<ReportDecision> ReportDecisions => Set<ReportDecision>();

    public DbSet<DeletedDocument> DeletedDocuments => Set<DeletedDocument>();

    public DbSet<DeletedTopic> DeletedTopics => Set<DeletedTopic>();

    // Own cards that may be learned. Flagged, suspended or without a known, shown topic a card pauses.
    public IQueryable<Card> LearnableCards => Cards.Where(card =>
        card.FlaggedAt == null && !card.Suspended && KnownTopics.Any(topic => topic.TopicId == card.TopicId && !topic.Hidden));

    // New cards and those whose day has come.
    public IQueryable<Card> DueCards(DateOnly studyDay) =>
        LearnableCards.Where(card => card.DueOn == null || card.DueOn <= studyDay);

    // Own cards left behind by a topic. The others go with it, and a flagged card shows nowhere.
    public IQueryable<Card> CardsWithoutTopic => Cards.Where(card =>
        card.Origin == CardOrigin.Own && card.FlaggedAt == null && !KnownTopics.Any(topic => topic.TopicId == card.TopicId));

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var card = modelBuilder.Entity<Card>();
        card.Property(entry => entry.Id).ValueGeneratedNever();
        card.Property(entry => entry.Front).HasMaxLength(Card.FrontMaxLength);
        card.Property(entry => entry.Back).HasMaxLength(Card.BackMaxLength);
        card.Property(entry => entry.ReportReason).HasConversion<string>().HasMaxLength(16);

        card.Ignore(entry => entry.Source);
        card.Property(entry => entry.Origin).HasConversion<string>().HasMaxLength(20);
        card.Property(entry => entry.ModelId).HasMaxLength(Card.ModelIdMaxLength);
        card.Property(entry => entry.PromptVersion).HasMaxLength(Card.PromptVersionMaxLength);
        card.Property(entry => entry.Explanation).HasMaxLength(Card.ExplanationMaxLength);
        card.HasIndex(entry => new { entry.OwnerId, entry.DocumentId });

        // Two saves at once leave one card. Null never collides.
        card.HasIndex(entry => new { entry.OwnerId, entry.QuestionId }).IsUnique();
        card.HasIndex(entry => new { entry.OwnerId, entry.TopicId });
        card.HasIndex(entry => new { entry.OwnerId, entry.DueOn });

        // Two changes at once: the later one updates no row, reads the card again and retries.
        card.Property(entry => entry.Version).IsConcurrencyToken();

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

        var decision = modelBuilder.Entity<ReportDecision>();
        decision.Property(entry => entry.Id).ValueGeneratedNever();
        decision.Property(entry => entry.Verdict).HasConversion<string>().HasMaxLength(16);
        decision.Property(entry => entry.Reason).HasConversion<string>().HasMaxLength(16);
        decision.HasIndex(entry => entry.ItemId);
        decision.HasIndex(entry => entry.QuestionId);

        modelBuilder.Entity<DeletedDocument>().HasKey(entry => new { entry.OwnerId, entry.DocumentId });

        var deletedTopic = modelBuilder.Entity<DeletedTopic>();
        deletedTopic.HasKey(entry => new { entry.OwnerId, entry.TopicId });
        deletedTopic.HasIndex(entry => entry.DeletedAt);
    }
}