using System.Reflection;

using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Services.Planning.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.ArchitectureTests;

// #573: a new table can't be forgotten in the export of a user's data.
public class UserDataExportTests
{
    [Fact]
    public void EveryTable_IsExported_OrSaysWhyNot() =>
        Rules.AssertNone(
            ServiceProject.ReadAll(Repository.Root).SelectMany(project => project.Load() is { } assembly
                ? Violations(assembly)
                : [$"{project.Name} is not referenced by Edvaniq.ArchitectureTests, so its export stays unchecked"]),
            "Export of a user's data", "docs/service-internals.md");

    [Fact]
    public void EveryServiceWithADatabase_HasTheCommand() =>
        Assert.All(
            ServiceProject.ReadAll(Repository.Root).Where(project => project.Load() is { } assembly && PlansIn(assembly).Any()),
            project => Assert.Contains(
                "ExportCommand.Run(",
                File.ReadAllText(Path.Combine(Path.GetDirectoryName(project.File)!, "..", $"{ServiceProject.Prefix}{project.Service}.Api", "Program.cs")),
                StringComparison.Ordinal));

    [Fact]
    public void TableOutsideThePlan_IsReported()
    {
        var gaps = Gaps(typeof(PlanningDbContext).Assembly, new EmptyPlan());

        Assert.Contains("LearningGoal is neither exported nor left out with a reason", gaps);
        Assert.Contains("PingRecord is neither exported nor left out with a reason", gaps);
    }

    [Fact]
    public void SecretInAnExportedTable_IsReported() =>
        Assert.Contains(
            "Account.PasswordHash looks like a secret, leave it out with a reason",
            Gaps(typeof(IdentityDbContext).Assembly, new CarelessPlan()));

    // Whoever adds a table with text of the AI has to mark it in the export too
    [Fact]
    public void AiTextInAnExportedTable_NeedsItsColumns()
    {
        Assert.Contains(
            "Card has a PromptVersion, name its columns with text of the AI or say why it has none",
            Gaps(typeof(FlashcardsDbContext).Assembly, new UnmarkedPlan()));
        Assert.Contains("Card.Question is no column any more", Gaps(typeof(FlashcardsDbContext).Assembly, new OutdatedPlan()));
    }

    private static IEnumerable<string> Violations(Assembly assembly)
    {
        var (withoutFactory, contexts) = DesignTimeContexts.Find(assembly.GetTypes());
        if (contexts.Count == 0 && withoutFactory.Count == 0)
        {
            return [];
        }

        var plans = PlansIn(assembly).ToList();
        return plans.Count == 1
            ? Gaps(assembly, (ExportPlan)Activator.CreateInstance(plans[0])!)
            : [$"{assembly.GetName().Name} has {plans.Count} export plans instead of one"];
    }

    private static IEnumerable<Type> PlansIn(Assembly assembly) =>
        assembly.GetTypes().Where(type => typeof(ExportPlan).IsAssignableFrom(type) && !type.IsAbstract);

    private static List<string> Gaps(Assembly assembly, ExportPlan plan) =>
        [.. DesignTimeContexts.Find(assembly.GetTypes()).Create.SelectMany(create =>
        {
            using DbContext context = create();
            return plan.Gaps(context.Model).ToList();
        })];

    private sealed class EmptyPlan : ExportPlan;

    private sealed class UnmarkedPlan : ExportPlan
    {
        public UnmarkedPlan() => Table<Card>("Karteikarten");
    }

    private sealed class OutdatedPlan : ExportPlan
    {
        public OutdatedPlan()
        {
            Table<Card>("Karteikarten");
            AiText<Card>("Question");
        }
    }

    private sealed class CarelessPlan : ExportPlan
    {
        public CarelessPlan() => Table<Account>("Konto", _ => _ => false);
    }
}