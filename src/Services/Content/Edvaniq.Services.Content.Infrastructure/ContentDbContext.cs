using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class ContentDbContext(DbContextOptions<ContentDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<Document> Documents => Set<Document>();

    public DbSet<Section> Sections => Set<Section>();

    public DbSet<DocumentPage> DocumentPages => Set<DocumentPage>();

    public DbSet<QuestionPool> QuestionPools => Set<QuestionPool>();

    public DbSet<PoolMaterial> PoolMaterials => Set<PoolMaterial>();

    public DbSet<PoolQuestion> PoolQuestions => Set<PoolQuestion>();

    public DbSet<AiAttempt> AiAttempts => Set<AiAttempt>();

    public DbSet<AiUsageDay> AiUsageDays => Set<AiUsageDay>();

    public DbSet<AiAnswer> AiAnswers => Set<AiAnswer>();

    public DbSet<AiSwitch> AiSwitches => Set<AiSwitch>();

    public DbSet<AiProviderCheck> AiProviderChecks => Set<AiProviderCheck>();

    public DbSet<PageCharge> PageCharges => Set<PageCharge>();

    public DbSet<GenerationCharge> GenerationCharges => Set<GenerationCharge>();

    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();

    public DbSet<TopicSummary> TopicSummaries => Set<TopicSummary>();

    public DbSet<CardRequest> CardRequests => Set<CardRequest>();

    public DbSet<CardRequestSection> CardRequestSections => Set<CardRequestSection>();

    public DbSet<TopicOutline> TopicOutlines => Set<TopicOutline>();

    public DbSet<Lesson> Lessons => Set<Lesson>();

    public DbSet<DemoGoal> DemoGoals => Set<DemoGoal>();

    public DbSet<DeletedLearningGoal> DeletedLearningGoals => Set<DeletedLearningGoal>();

    public DbSet<TopicSummarySection> TopicSummarySections => Set<TopicSummarySection>();

    public DbSet<ReportDecision> ReportDecisions => Set<ReportDecision>();

    public const string DuplicateIndex = "IX_Documents_Material";

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var document = modelBuilder.Entity<Document>();
        document.Property(item => item.Title).HasMaxLength(Document.TitleMaxLength);

        // TEXT ends at 64 KB, 200,000 characters of UTF-8 need up to 800 KB.
        document.Property(item => item.Text).HasColumnType("mediumtext");

        // A default in the database, so a document written by the code before #349 is material too.
        document.Property(item => item.Origin).HasDefaultValue(DocumentOrigin.Material);
        // The status says which job has a document. Whoever saves a new one first wins, a second worker on the same
        // document fails at its save instead of reporting it twice.
        document.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        // The topics stay in analysis while the questions follow, so the status alone doesn't tell two analyzers apart.
        document.Property(item => item.AnalyzedAt).IsConcurrencyToken();
        // Of two workers reading the same file only the first one stores its text.
        document.Property(item => item.TextExtractedAt).IsConcurrencyToken();
        document.Property(item => item.FailureReason).HasMaxLength(Document.FailureReasonMaxLength);
        document.Property(item => item.FailureCode).HasConversion<string>().HasMaxLength(24);
        document.Property(item => item.Level).HasMaxLength(Document.LevelMaxLength);
        document.Property(item => item.OutputLanguage).HasMaxLength(Document.OutputLanguageMaxLength);
        document.Property(item => item.FileFormat).HasConversion<string>().HasMaxLength(16);
        document.Property(item => item.MaterialConfirmationVersion).HasMaxLength(MaterialConfirmation.VersionMaxLength);

        // #530: one document per material in a goal, also for two uploads at once. Null twice is allowed.
        document.Property(item => item.ContentHash).HasMaxLength(MaterialHash.Length).IsFixedLength();
        document.HasIndex(item => new { item.OwnerId, item.LearningGoalId, item.ContentHash }).IsUnique().HasDatabaseName(DuplicateIndex);

        // A document takes its sections along when it goes. Each place in a document exists once, so splitting the
        // same document again cannot add a section twice.
        var section = modelBuilder.Entity<Section>();
        section.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        section.HasIndex(item => new { item.DocumentId, item.Ordinal }).IsUnique();

        // The pages of a document read from a file, each number once.
        var page = modelBuilder.Entity<DocumentPage>();
        page.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        page.HasIndex(item => new { item.DocumentId, item.Number }).IsUnique();

        // One pool per topic. A second worker with the same topic fails at its save instead of sending the questions twice.
        var pool = modelBuilder.Entity<QuestionPool>();
        pool.HasKey(item => item.TopicId);
        pool.Property(item => item.TopicId).ValueGeneratedNever();
        pool.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        pool.Property(item => item.QuestionKeys).HasMaxLength(QuestionPool.KeysMaxLength);

        // Defaults in the database, so a pool written by the code before #339 gets valid values too.
        pool.Property(item => item.TopUps).HasDefaultValue(0);
        pool.Property(item => item.TopUpOutages).HasDefaultValue(0);
        pool.Property(item => item.TopUpStopped).HasDefaultValue(false);
        pool.Property(item => item.Rounds).HasDefaultValue(0);

        // The material of a pool goes with its section and with its pool (#915).
        var material = modelBuilder.Entity<PoolMaterial>();
        material.HasKey(item => new { item.TopicId, item.SectionId });
        material.HasOne<QuestionPool>().WithMany().HasForeignKey(item => item.TopicId).OnDelete(DeleteBehavior.Cascade);
        material.HasOne<Section>().WithMany().HasForeignKey(item => item.SectionId).OnDelete(DeleteBehavior.Cascade);
        material.Property(item => item.QuestionKeys).HasColumnType("text");

        // The texts of the questions a pool sent go with their section and with their pool, like the keys (#1106).
        var question = modelBuilder.Entity<PoolQuestion>();
        question.HasKey(item => new { item.TopicId, item.Key });
        question.Property(item => item.Key).HasMaxLength(QuestionPool.KeyLength).IsFixedLength();
        question.Property(item => item.Text).HasMaxLength(QuestionGeneration.TextMaxLength);
        question.HasOne<QuestionPool>().WithMany().HasForeignKey(item => item.TopicId).OnDelete(DeleteBehavior.Cascade);
        question.HasOne<Section>().WithMany().HasForeignKey(item => item.SectionId).OnDelete(DeleteBehavior.Cascade);
        pool.HasIndex(item => new { item.Questions, item.NextTopUpAt });

        // No foreign key to the document: what an attempt cost stays when the document goes.
        var attempt = modelBuilder.Entity<AiAttempt>();
        attempt.Property(item => item.Purpose).HasMaxLength(AiAttempt.PurposeMaxLength);
        attempt.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        attempt.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);
        attempt.Property(item => item.Outcome).HasConversion<string>().HasMaxLength(16);
        attempt.Property(item => item.Cost).HasPrecision(18, 10);
        attempt.HasIndex(item => item.CalledAt);
        attempt.HasIndex(item => item.DocumentId);
        attempt.HasIndex(item => new { item.CallId, item.Attempt }).IsUnique();

        // One charge per document, a retry takes nothing twice. The sum of a day reads by owner and day.
        var charge = modelBuilder.Entity<PageCharge>();
        charge.HasIndex(item => item.DocumentId).IsUnique();
        charge.HasIndex(item => new { item.OwnerId, item.StudyDay });

        // One charge per topic and round, a retry takes nothing twice. The default keeps the code before #339 writing.
        var generation = modelBuilder.Entity<GenerationCharge>();
        generation.Property(item => item.Round).HasDefaultValue(0);
        generation.Property(item => item.ForLesson).HasDefaultValue(false);
        generation.HasIndex(item => new { item.TopicId, item.Round }).IsUnique();
        generation.HasIndex(item => new { item.OwnerId, item.StudyDay });

        // The answers go with the document that asked for them. One per request and user: of two workers storing the
        // same answer the second one fails at its save and loses nothing.
        var answer = modelBuilder.Entity<AiAnswer>();
        answer.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        answer.Property(item => item.Key).HasMaxLength(AiAnswer.KeyLength).IsFixedLength();
        answer.Property(item => item.Purpose).HasMaxLength(AiAttempt.PurposeMaxLength);
        answer.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);
        answer.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        answer.Property(item => item.Answer).HasColumnType("longtext");
        answer.HasIndex(item => new { item.OwnerId, item.Key }).IsUnique();

        var aiSwitch = modelBuilder.Entity<AiSwitch>();
        aiSwitch.Property(item => item.Id).ValueGeneratedNever();
        aiSwitch.Property(item => item.MonthlyBudget).HasPrecision(18, 6);

        modelBuilder.Entity<AiProviderCheck>().Property(item => item.Id).ValueGeneratedNever();

        var day = modelBuilder.Entity<AiUsageDay>();
        day.HasKey(item => new { item.Day, item.Purpose, item.Model, item.PromptVersion });
        day.Property(item => item.Purpose).HasMaxLength(AiAttempt.PurposeMaxLength);
        day.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        day.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);
        day.Property(item => item.Cost).HasPrecision(18, 10);

        // The id names the bytes in the file store, so the code that wrote them sets it.
        modelBuilder.Entity<StoredFile>().Property(item => item.Id).ValueGeneratedNever();

        // #344: one summary per topic and length. Its sections go with it, and with every document they come from.
        modelBuilder.Entity<DemoGoal>().HasKey(item => item.OwnerId);

        var deletedGoal = modelBuilder.Entity<DeletedLearningGoal>();
        deletedGoal.HasKey(item => new { item.OwnerId, item.LearningGoalId });
        deletedGoal.HasIndex(item => item.DeletedAt);

        var summary = modelBuilder.Entity<TopicSummary>();
        summary.Property(item => item.Id).ValueGeneratedNever();
        summary.Property(item => item.Length).HasConversion<string>().HasMaxLength(16);
        summary.Property(item => item.Status).HasConversion<string>().HasMaxLength(16);
        summary.Property(item => item.FailureCode).HasConversion<string>().HasMaxLength(32);
        summary.Property(item => item.FailureReason).HasMaxLength(Document.FailureReasonMaxLength);
        summary.Property(item => item.Text).HasMaxLength(TopicSummaryGeneration.TextMaxLength);
        summary.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        summary.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);
        summary.Property(item => item.ReportReason).HasConversion<string>().HasMaxLength(16);
        summary.HasIndex(item => new { item.OwnerId, item.TopicId, item.Length }).IsUnique();
        summary.HasIndex(item => new { item.Status, item.NextAttemptAt });
        summary.HasMany(item => item.Sections).WithOne().HasForeignKey(item => item.SummaryId).OnDelete(DeleteBehavior.Cascade);
        summary.Navigation(item => item.Sections).UsePropertyAccessMode(PropertyAccessMode.Field);

        var decision = modelBuilder.Entity<ReportDecision>();
        decision.Property(item => item.Id).ValueGeneratedNever();
        decision.Property(item => item.Verdict).HasConversion<string>().HasMaxLength(16);
        decision.Property(item => item.Reason).HasConversion<string>().HasMaxLength(16);

        var outline = modelBuilder.Entity<TopicOutline>();
        outline.Property(item => item.Id).ValueGeneratedNever();
        outline.Property(item => item.Subject).HasMaxLength(TopicOutline.SubjectMaxLength);
        outline.Property(item => item.Goal).HasMaxLength(TopicOutline.GoalMaxLength);
        outline.Property(item => item.Status).HasConversion<string>().HasMaxLength(16);
        outline.Property(item => item.FailureCode).HasConversion<string>().HasMaxLength(32);
        outline.Property(item => item.FailureReason).HasMaxLength(Document.FailureReasonMaxLength);
        outline.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        outline.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);
        outline.Property(item => item.InputHash).HasMaxLength(MaterialHash.Length);
        outline.HasIndex(item => new { item.Status, item.NextAttemptAt });
        outline.HasIndex(item => new { item.OwnerId, item.InputHash });

        // One confirmed outline per goal, two at once collide on the places
        var lesson = modelBuilder.Entity<Lesson>();
        lesson.HasKey(item => item.DocumentId);
        lesson.Property(item => item.DocumentId).ValueGeneratedNever();
        lesson.HasOne<Document>().WithOne().HasForeignKey<Lesson>(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        lesson.HasIndex(item => new { item.OwnerId, item.LearningGoalId, item.Position }).IsUnique();
        lesson.HasIndex(item => item.OutlineId);
        lesson.Property(item => item.Generations).HasDefaultValue(Lesson.MinGenerations);
        lesson.Property(item => item.Model).HasMaxLength(AiAttempt.ModelMaxLength);
        lesson.Property(item => item.PromptVersion).HasMaxLength(AiAttempt.PromptVersionMaxLength);

        var summarySection = modelBuilder.Entity<TopicSummarySection>();
        summarySection.Property(item => item.Id).ValueGeneratedNever();
        summarySection.HasIndex(item => item.DocumentId);

        var cardRequest = modelBuilder.Entity<CardRequest>();
        cardRequest.Property(item => item.Id).ValueGeneratedNever();
        cardRequest.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        cardRequest.Property(item => item.Round).IsConcurrencyToken();
        cardRequest.Property(item => item.SentKeys).HasMaxLength(CardRequest.KeysMaxLength);
        cardRequest.Property(item => item.FailureCode).HasConversion<string>().HasMaxLength(32);
        cardRequest.Property(item => item.FailureReason).HasMaxLength(Document.FailureReasonMaxLength);
        cardRequest.Ignore(item => item.Keys);
        cardRequest.HasIndex(item => new { item.OwnerId, item.TopicId }).IsUnique();
        cardRequest.HasIndex(item => new { item.Status, item.NextAttemptAt });
        cardRequest.HasMany(item => item.Sections).WithOne().HasForeignKey(item => item.RequestId).OnDelete(DeleteBehavior.Cascade);
        cardRequest.Navigation(item => item.Sections).UsePropertyAccessMode(PropertyAccessMode.Field);

        var cardRequestSection = modelBuilder.Entity<CardRequestSection>();
        cardRequestSection.Property(item => item.Id).ValueGeneratedNever();
        cardRequestSection.HasIndex(item => item.DocumentId);
    }
}