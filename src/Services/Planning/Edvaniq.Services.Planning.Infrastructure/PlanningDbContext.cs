using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Planning.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Edvaniq.Services.Planning.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class PlanningDbContext(DbContextOptions<PlanningDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<ExampleItem> ExampleItems => Set<ExampleItem>();

    public DbSet<PingRecord> Pings => Set<PingRecord>();

    public DbSet<KnownTopic> KnownTopics => Set<KnownTopic>();

    public DbSet<TopicsSnapshot> TopicsSnapshots => Set<TopicsSnapshot>();

    public DbSet<LearningGoal> LearningGoals => Set<LearningGoal>();

    public DbSet<DeletedLearningGoal> DeletedLearningGoals => Set<DeletedLearningGoal>();

    public DbSet<OwnerlessGoalDeletion> OwnerlessGoalDeletions => Set<OwnerlessGoalDeletion>();

    public DbSet<DefaultGoalDeletions> DefaultGoalDeletions => Set<DefaultGoalDeletions>();

    public DbSet<DailyBudgetSetting> DailyBudgets => Set<DailyBudgetSetting>();

    public DbSet<DoneBlock> DoneBlocks => Set<DoneBlock>();

    public DbSet<PlannedBlock> PlannedBlocks => Set<PlannedBlock>();

    public DbSet<PlanMemory> PlanMemories => Set<PlanMemory>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<Review> Reviews => Set<Review>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ExampleItem>().Property(item => item.Text).HasMaxLength(ExampleItem.TextMaxLength);

        // The id of the default goal comes from the user id, the key keeps it to one per user.
        var goal = modelBuilder.Entity<LearningGoal>();
        goal.Property(item => item.Id).ValueGeneratedNever();

        // The choices as their names, readable in the database and safe to extend.
        goal.Property(item => item.Kind).HasConversion<string>().HasMaxLength(32);
        goal.Property(item => item.Name).HasMaxLength(LearningGoalFields.NameMaxLength);
        goal.Property(item => item.ExamType).HasConversion<string>().HasMaxLength(32);
        goal.Property(item => item.Level).HasConversion<string>().HasMaxLength(32);
        goal.Property(item => item.OutputLanguage).HasMaxLength(8);
        goal.Property(item => item.Goal).HasMaxLength(LearningGoalFields.GoalMaxLength);

        // No key to LearningGoal, that row is gone.
        var deletedGoal = modelBuilder.Entity<DeletedLearningGoal>();
        deletedGoal.HasKey(item => new { item.OwnerId, item.LearningGoalId });
        deletedGoal.Property(item => item.LearningGoalId).ValueGeneratedNever();
        deletedGoal.HasIndex(item => item.DeletedAt);

        var ownerlessGoal = modelBuilder.Entity<OwnerlessGoalDeletion>();
        ownerlessGoal.HasKey(item => item.LearningGoalId);
        ownerlessGoal.Property(item => item.LearningGoalId).ValueGeneratedNever();
        ownerlessGoal.HasIndex(item => item.DeletedAt);

        var defaultGoalDeletions = modelBuilder.Entity<DefaultGoalDeletions>();
        defaultGoalDeletions.HasKey(item => item.OwnerId);
        defaultGoalDeletions.Property(item => item.Count).IsConcurrencyToken();

        // Topics of Knowledge, only ids (TopicsChanged).
        var topic = modelBuilder.Entity<KnownTopic>();
        topic.HasKey(item => item.TopicId);
        topic.Property(item => item.TopicId).ValueGeneratedNever();
        topic.HasIndex(item => new { item.OwnerId, item.LearningGoalId });

        var snapshot = modelBuilder.Entity<TopicsSnapshot>();
        snapshot.HasKey(item => new { item.OwnerId, item.LearningGoalId });
        snapshot.Property(item => item.ChangedAt).IsConcurrencyToken();

        // One stored budget per user.
        modelBuilder.Entity<DailyBudgetSetting>().HasKey(item => item.OwnerId);

        // Done blocks (#375). Their id comes from the plan. Deleting the goal deletes its blocks.
        var done = modelBuilder.Entity<DoneBlock>();
        done.Property(item => item.Id).ValueGeneratedNever();
        done.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16);
        done.HasIndex(item => new { item.OwnerId, item.LearningGoalId, item.StudyDay });
        done.HasOne<LearningGoal>().WithMany().HasForeignKey(item => item.LearningGoalId).OnDelete(DeleteBehavior.Cascade);

        // no key to LearningGoal, the default goal may not be stored yet
        var planned = modelBuilder.Entity<PlannedBlock>();
        planned.Property(item => item.Id).ValueGeneratedNever();
        planned.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16);
        planned.Property(item => item.Reason).HasConversion<string>().HasMaxLength(16);
        planned.HasIndex(item => new { item.OwnerId, item.StudyDay });
        planned.HasIndex(item => item.StudyDay);

        // one row per user, of two plans kept at once the token or the key lets one through
        var memory = modelBuilder.Entity<PlanMemory>();
        memory.HasKey(item => item.OwnerId);
        memory.Property(item => item.Version).IsConcurrencyToken();
        AsJson(memory.Property(item => item.Goals));
        AsJson(memory.Property(item => item.Days));
        memory.HasIndex(item => item.OldestDay);

        // Sessions (#376). MySQL allows any number of NULLs in a unique index, so ended sessions don't count and of the
        // running ones there is one per user.
        var session = modelBuilder.Entity<Session>();
        session.Property(item => item.Id).ValueGeneratedNever();
        session.Property(item => item.ActiveOwnerId).HasMaxLength(128).HasAnnotation(CollationAnnotation, OwnerIdCollation);
        session.HasIndex(item => item.ActiveOwnerId).IsUnique();
        session.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16);
        session.Ignore(item => item.Steps);
        session.Ignore(item => item.ActiveSeconds);

        // Of two signals at once only one counts the gap (#394), the other one goes again on the stored session.
        session.Property(item => item.LastActivityAt).IsConcurrencyToken();
        session.Property(item => item.Outcome).HasConversion<string>().HasMaxLength(16);
        session.HasOne<LearningGoal>().WithMany().HasForeignKey(item => item.LearningGoalId).OnDelete(DeleteBehavior.Cascade);

        // ids of other services as json, their rows would never be joined
        var review = modelBuilder.Entity<Review>();
        review.HasKey(item => item.SessionId);
        review.Property(item => item.SessionId).ValueGeneratedNever();
        AsJson(review.Property(item => item.CardTopicIds));
        AsJson(review.Property(item => item.QuestionIds));
        AsJson(review.Property(item => item.Refresh));
        AsJson(review.Property(item => item.EarlierSessionIds));
        review.Ignore(item => item.SessionIds);
        session.HasOne(item => item.Review).WithOne().HasForeignKey<Review>(item => item.SessionId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void AsJson<T>(PropertyBuilder<IReadOnlyList<T>> property) =>
        property.HasColumnType("json").HasConversion(
            items => JsonSerializer.Serialize(items, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? new List<T>(),
            new ValueComparer<IReadOnlyList<T>>(
                (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
                items => items.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
                items => items.ToList()));
}