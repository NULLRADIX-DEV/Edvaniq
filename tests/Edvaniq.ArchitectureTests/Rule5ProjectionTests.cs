using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Edvaniq.ArchitectureTests;

// Rule 5 in docs/architecture.md: no projections of foreign data. No DbContext of a service maps a type from another
// service, and no Domain references a .Contracts.
public class Rule5ProjectionTests
{
    [Fact]
    public void DbContexts_MapNoTypeOfAnotherService() =>
        Rules.AssertNone(ProjectionRule.Violations(ServiceProject.ReadAll(Repository.Root)), "Rule 5");

    [Fact]
    public void Domains_ReferenceNoContracts() =>
        Rules.AssertNone(ProjectionRule.DomainReferences(ServiceProject.ReadAll(Repository.Root)), "Rule 5");

    [Fact]
    public void PlanningDbContext_InAnotherService_IsReported()
    {
        var violations = ProjectionRule.Check("Content", typeof(PlanningDbContext).Assembly.GetTypes());

        Assert.Equal(
            [
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.BlockKind from Planning at DoneBlock.Kind",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.BlockKind from Planning at PlannedBlock.Kind",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.BlockKind from Planning at Session.Kind",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.BlockReasonKind from Planning at PlannedBlock.Reason",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.DailyBudgetSetting from Planning at DailyBudgetSetting",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.DefaultGoalDeletions from Planning at DefaultGoalDeletions",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.DeletedLearningGoal from Planning at DeletedLearningGoal",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.DoneBlock from Planning at DoneBlock",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.ExamType from Planning at LearningGoal.ExamType",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.ExampleItem from Planning at ExampleItem",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.KeptGoal from Planning at PlanMemory.Goals",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.KnownTopic from Planning at KnownTopic",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.LearningGoal from Planning at LearningGoal",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.LearningGoalKind from Planning at LearningGoal.Kind",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.LearningLevel from Planning at LearningGoal.Level",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.OwnerlessGoalDeletion from Planning at OwnerlessGoalDeletion",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.PingRecord from Planning at PingRecord",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.PlanMemory from Planning at PlanMemory",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.PlannedBlock from Planning at PlannedBlock",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.PlannedDay from Planning at PlanMemory.Days",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.Review from Planning at Review",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.ReviewRefresh from Planning at Review.Refresh",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.ReviewSources from Planning at Review.Missing",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.Session from Planning at Session",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.SessionOutcome from Planning at Session.Outcome",
                "PlanningDbContext maps Edvaniq.Services.Planning.Domain.TopicsSnapshot from Planning at TopicsSnapshot",
            ],
            violations);
    }

    [Fact]
    public void PlanningDbContext_InPlanning_IsNotReported() =>
        Assert.Empty(ProjectionRule.Check("Planning", typeof(PlanningDbContext).Assembly.GetTypes()));

    [Fact]
    public void ForeignTypesInsideOwnEntities_AreReported()
    {
        var violations = ProjectionRule.Check("Content", [typeof(WrappingDbContext), typeof(WrappingDbContextFactory)]);

        Assert.Equal(
            [
                "WrappingDbContext maps Edvaniq.Services.Planning.Domain.ExampleItem from Planning at Note.Copies",
                "WrappingDbContext maps Edvaniq.Services.Planning.Domain.ExampleItem from Planning at Note.Copy",
            ],
            violations);
    }

    [Fact]
    public void DbContextWithoutDesignTimeFactory_IsReported()
    {
        var violations = ProjectionRule.Check("Content", [typeof(WrappingDbContext)]);

        Assert.Equal(["WrappingDbContext has no IDesignTimeDbContextFactory, so its model stays unchecked"], violations);
    }

    [Fact]
    public void ProjectNotReferencedByTheTests_IsReported()
    {
        using var services = new FakeServices().Project("Sample", "Edvaniq.Services.Sample.Infrastructure");

        var violations = ProjectionRule.Violations(services.Read());

        Assert.Equal(["Edvaniq.Services.Sample.Infrastructure is not referenced by Edvaniq.ArchitectureTests, so its DbContexts stay unchecked"], violations);
    }

    [Fact]
    public void DomainReferencingContracts_IsReported()
    {
        using var services = new FakeServices()
            .Project("Planning", "Edvaniq.Services.Planning.Domain", "Edvaniq.BuildingBlocks.Domain", "Edvaniq.Services.Content.Contracts")
            .Project("Planning", "Edvaniq.Services.Planning.Application", "Edvaniq.Services.Content.Contracts");

        var violations = ProjectionRule.DomainReferences(services.Read());

        Assert.Equal(["Edvaniq.Services.Planning.Domain references Edvaniq.Services.Content.Contracts"], violations);
    }

    // An entity of its own that keeps a copy of Planning's ExampleItem as a complex type and a list of them in a column.
    private sealed class Note
    {
        public int Id { get; set; }

        public ExampleItem Copy { get; set; } = new("owner", "text");

        public List<ExampleItem> Copies { get; set; } = [];
    }

    private sealed class WrappingDbContext(DbContextOptions<WrappingDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var note = modelBuilder.Entity<Note>();
            note.ComplexProperty(item => item.Copy);
            note.Property(item => item.Copies).HasConversion(copies => copies.Count, count => new List<ExampleItem>());
        }
    }

    private sealed class WrappingDbContextFactory : IDesignTimeDbContextFactory<WrappingDbContext>
    {
        public WrappingDbContext CreateDbContext(string[] args) =>
            new(new DbContextOptionsBuilder<WrappingDbContext>().UseMySQL("Server=localhost;Database=contentdb").Options);
    }
}