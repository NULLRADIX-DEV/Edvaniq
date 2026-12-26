using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Edvaniq.Services.Assessment.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class AssessmentDbContext(DbContextOptions<AssessmentDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public const string CheckIndex = "IX_Attempts_CheckPosition";

    // Option indexes as a json array. Null stays null in the column.
    private static readonly ValueConverter<IReadOnlyList<int>?, string> IndexesConverter = new(
        indexes => JsonSerializer.Serialize(indexes, JsonSerializerOptions.Web),
        json => JsonSerializer.Deserialize<List<int>>(json, JsonSerializerOptions.Web) ?? new List<int>());

    private static readonly ValueComparer<IReadOnlyList<int>?> IndexesComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        indexes => indexes == null ? 0 : indexes.Aggregate(0, HashCode.Combine),
        indexes => indexes == null ? null : indexes.ToList());

    public DbSet<Question> Questions => Set<Question>();

    public DbSet<Attempt> Attempts => Set<Attempt>();

    public DbSet<BlockQuiz> BlockQuizzes => Set<BlockQuiz>();

    public DbSet<KnownTopic> KnownTopics => Set<KnownTopic>();

    public DbSet<TopicsSnapshot> TopicsSnapshots => Set<TopicsSnapshot>();

    public DbSet<DeletedDocument> DeletedDocuments => Set<DeletedDocument>();

    public DbSet<ReportDecision> ReportDecisions => Set<ReportDecision>();

    // Own questions allowed to be asked at all, also counted in the pools. A flagged one is paused.
    public IQueryable<Question> PlayableQuestions => Questions.Where(question => question.FlaggedAt == null);

    // Playable questions of a known, shown topic: what quizzes and the mistakes list ask.
    public IQueryable<Question> DeliverableQuestions =>
        PlayableQuestions.Where(question => KnownTopics.Any(topic => topic.TopicId == question.TopicId && !topic.Hidden));

    // A flagged question goes while it is open and stays once answered.
    public IQueryable<AskedRow> AskedQuestions(IQueryable<Attempt> attempts) =>
        attempts.Join(Questions, attempt => attempt.QuestionId, question => question.Id, (attempt, question) => new AskedRow { Attempt = attempt, Question = question })
            .Where(row => row.Question.FlaggedAt == null || row.Attempt.Answered);

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var question = modelBuilder.Entity<Question>();
        question.Property(entry => entry.Id).ValueGeneratedNever();
        question.Property(entry => entry.Text).HasMaxLength(Question.TextMaxLength);
        question.Property(entry => entry.Explanation).HasMaxLength(Question.ExplanationMaxLength);
        question.Property(entry => entry.ModelId).HasMaxLength(Question.ModelIdMaxLength);
        question.Property(entry => entry.PromptVersion).HasMaxLength(Question.PromptVersionMaxLength);

        // A json column lives outside the row, so the options never count against MySQL's row size.
        question.Property(entry => entry.Options)
            .HasColumnType("json")
            .HasConversion(
                options => JsonSerializer.Serialize(options, JsonSerializerOptions.Web),
                json => JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Web) ?? new List<string>(),
                new ValueComparer<IReadOnlyList<string>>(
                    (left, right) => left!.SequenceEqual(right!),
                    options => options.Aggregate(0, (hash, option) => HashCode.Combine(hash, option.GetHashCode(StringComparison.Ordinal))),
                    options => options.ToList()));

        question.Property(entry => entry.Answers).HasColumnType("json").HasConversion(IndexesConverter, IndexesComparer);

        question.HasIndex(entry => new { entry.OwnerId, entry.DocumentId, entry.TopicPosition });
        question.HasIndex(entry => new { entry.OwnerId, entry.TopicId });

        // Two flags at once: the later one updates no row and sends no second ItemFlagged.
        question.Property(entry => entry.FlaggedAt).IsConcurrencyToken();
        question.Property(entry => entry.ReportReason).HasConversion<string>().HasMaxLength(16);

        var attempt = modelBuilder.Entity<Attempt>();
        attempt.Property(entry => entry.Id).ValueGeneratedNever();
        attempt.Property(entry => entry.Options).HasColumnType("json").HasConversion(IndexesConverter, IndexesComparer);

        // Two answers at once: the later one updates no row and gets the stored answer instead.
        attempt.Property(entry => entry.Answered).IsConcurrencyToken();

        // An answer and the end of its short test at once: the later one starts over.
        attempt.Property(entry => entry.Finished).IsConcurrencyToken();
        attempt.HasIndex(entry => entry.OwnerId);

        // One set of check questions per session and topic (#1164). Null positions never collide.
        attempt.HasIndex(entry => new { entry.OwnerId, entry.SessionId, entry.TopicId, entry.CheckPosition })
            .IsUnique()
            .HasDatabaseName(CheckIndex);

        // The retention finds the old ones by these (#962).
        attempt.HasIndex(entry => entry.AskedAt);

        // Two first calls at once leave one of each kind. Its attempts go with it.
        var quiz = modelBuilder.Entity<BlockQuiz>();
        quiz.Property(entry => entry.Id).ValueGeneratedNever();
        quiz.Property(entry => entry.Kind).HasConversion<string>().HasMaxLength(16);
        quiz.HasIndex(entry => new { entry.OwnerId, entry.BlockId, entry.Kind }).IsUnique();
        quiz.HasIndex(entry => entry.CreatedAt);
        attempt.HasOne<BlockQuiz>().WithMany().HasForeignKey(entry => entry.QuizId).OnDelete(DeleteBehavior.Cascade);

        // Topics of Knowledge, only ids (TopicsChanged).
        var topic = modelBuilder.Entity<KnownTopic>();
        topic.HasKey(item => item.TopicId);
        topic.Property(item => item.TopicId).ValueGeneratedNever();
        topic.HasIndex(item => new { item.OwnerId, item.LearningGoalId });

        var snapshot = modelBuilder.Entity<TopicsSnapshot>();
        snapshot.HasKey(item => new { item.OwnerId, item.LearningGoalId });
        snapshot.Property(item => item.ChangedAt).IsConcurrencyToken();

        var deleted = modelBuilder.Entity<DeletedDocument>();
        deleted.HasKey(item => new { item.OwnerId, item.DocumentId });
        deleted.Property(item => item.DocumentId).ValueGeneratedNever();

        var decision = modelBuilder.Entity<ReportDecision>();
        decision.Property(entry => entry.Id).ValueGeneratedNever();
        decision.Property(entry => entry.Verdict).HasConversion<string>().HasMaxLength(16);
        decision.Property(entry => entry.Reason).HasConversion<string>().HasMaxLength(16);
        decision.HasIndex(entry => entry.ItemId);
    }
}

public sealed class AskedRow
{
    public required Attempt Attempt { get; init; }

    public required Question Question { get; init; }
}