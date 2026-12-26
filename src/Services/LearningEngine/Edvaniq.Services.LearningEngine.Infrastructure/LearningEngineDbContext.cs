using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.LearningEngine.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class LearningEngineDbContext(DbContextOptions<LearningEngineDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<LearningRecord> LearningRecords => Set<LearningRecord>();

    public DbSet<KnownTopic> KnownTopics => Set<KnownTopic>();

    public DbSet<TopicsSnapshot> TopicsSnapshots => Set<TopicsSnapshot>();

    public DbSet<TopicIntroduction> TopicIntroductions => Set<TopicIntroduction>();

    public DbSet<MasteryCarry> MasteryCarries => Set<MasteryCarry>();

    public DbSet<SelfAssessment> SelfAssessments => Set<SelfAssessment>();

    public DbSet<FlaggedItem> FlaggedItems => Set<FlaggedItem>();

    public DbSet<DeletedTopic> DeletedTopics => Set<DeletedTopic>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var record = modelBuilder.Entity<LearningRecord>();
        record.HasKey(entry => entry.AnswerId);
        record.Property(entry => entry.AnswerId).ValueGeneratedNever();
        record.HasIndex(entry => new { entry.OwnerId, entry.TopicId });

        // The retention run looks for the oldest records (#365).
        record.HasIndex(entry => entry.AnsweredAt);

        // Topics of Knowledge, only ids (TopicsChanged).
        var topic = modelBuilder.Entity<KnownTopic>();
        topic.HasKey(item => item.TopicId);
        topic.Property(item => item.TopicId).ValueGeneratedNever();
        topic.HasIndex(item => new { item.OwnerId, item.LearningGoalId });

        var snapshot = modelBuilder.Entity<TopicsSnapshot>();
        snapshot.HasKey(item => new { item.OwnerId, item.LearningGoalId });
        snapshot.Property(item => item.ChangedAt).IsConcurrencyToken();

        // One per user and topic (SessionCompleted).
        var introduction = modelBuilder.Entity<TopicIntroduction>();
        introduction.HasKey(item => new { item.OwnerId, item.TopicId });

        // One per user and topic, what expired records left behind (#365).
        var carry = modelBuilder.Entity<MasteryCarry>();
        carry.HasKey(item => new { item.OwnerId, item.TopicId });
        carry.Property(item => item.Version).IsConcurrencyToken();

        modelBuilder.Entity<SelfAssessment>().HasKey(item => new { item.OwnerId, item.TopicId });

        // Two processes on the same item clash, the broker brings the loser's event again
        var flagged = modelBuilder.Entity<FlaggedItem>();
        flagged.HasKey(item => new { item.OwnerId, item.ItemId });
        flagged.Property(item => item.FlaggedAt).IsConcurrencyToken();
        flagged.Property(item => item.ReleasedAt).IsConcurrencyToken();
        flagged.Property(item => item.ResetAt).IsConcurrencyToken();

        modelBuilder.Entity<DeletedTopic>().HasKey(item => new { item.OwnerId, item.TopicId });
    }
}