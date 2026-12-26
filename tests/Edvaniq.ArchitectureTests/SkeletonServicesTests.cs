using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;

namespace Edvaniq.ArchitectureTests;

public sealed class SkeletonServicesTests
{
    private const string Rule = "Skeleton services";
    private const string Document = "docs/service-template.md";

    [Fact]
    public void Deployment_HasNoSkeletonService() =>
        Rules.AssertNone(InFile("deploy", "compose.yml"), Rule, Document);

    [Fact]
    public async Task AppHost_StartsNoSkeletonService()
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Edvaniq_AppHost>(
            TestContext.Current.CancellationToken);
        var resources = builder.Resources.Select(resource => resource.Name).ToList();

        Assert.Contains("planning-api", resources);
        Assert.Contains("planningdb", resources);
        Rules.AssertNone(SkeletonRule.InResources(resources, SkeletonRule.Services), Rule, Document);
    }

    [Theory]
    [InlineData("src/Gateway/Edvaniq.Gateway")]
    [InlineData("src/Clients/Edvaniq.Web")]
    public void GatewayAndWebHost_LeadToNoSkeletonService(string project)
    {
        var files = Directory.GetFiles(Path.Combine(Repository.Root, project), "appsettings*.json");

        Assert.Contains(files, file => File.ReadAllText(file).Contains("\"ReverseProxy\"", StringComparison.Ordinal));
        Rules.AssertNone(files.SelectMany(file => InFile(project, Path.GetFileName(file))), Rule, Document);
    }

    [Fact]
    public void SkeletonServices_HaveNoDatabaseUserDataOrEventHandler()
    {
        var projects = ServiceProject.ReadAll(Repository.Root).Where(project => SkeletonRule.Services.Contains(project.Service)).ToList();

        Assert.Equal(SkeletonRule.Services, projects.Select(project => project.Service).Distinct().Order(StringComparer.Ordinal));
        Rules.AssertNone(
            projects.SelectMany(project => project.Load() is { } assembly
                ? SkeletonRule.InTypes(project.Name, assembly.GetTypes())
                : [$"{project.Name} is not referenced by Edvaniq.ArchitectureTests, so it stays unchecked"]),
            Rule, Document);
    }

    [Theory]
    [InlineData("  tutor-api:")]
    [InlineData("    image: ghcr.io/nullradix-dev/edvaniq/tutor-api:sha-1")]
    [InlineData("    - path: tutor.env")]
    [InlineData("      services__tutor-api__http__0: http://nowhere:8080")]
    [InlineData("      ConnectionStrings__tutordb: Server=db")]
    [InlineData("\"Path\": \"/tutor/{**rest}\"")]
    [InlineData("\"Address\": \"https+http://tutor-api\"")]
    public void Mention_IsReported(string line) =>
        Assert.Contains("file:2 mentions Tutor", SkeletonRule.InText("file", $"first\n{line}\n", ["Tutor"]));

    [Fact]
    public void OtherWords_AreNotReported() =>
        Assert.Empty(SkeletonRule.InText("file", "tutorial-api: planning-api, mytutor", ["Tutor"]));

    [Fact]
    public void ResourcesOfASkeletonService_AreReported() =>
        Assert.Equal(
            ["the AppHost starts tutor-api of Tutor", "the AppHost starts tutordb of Tutor"],
            SkeletonRule.InResources(["planning-api", "tutor-api", "tutordb"], ["Tutor"]));

    [Fact]
    public void DatabaseUserDataAndEventHandler_AreReported()
    {
        Type[] types = [typeof(PlanningDbContext), typeof(LearningGoal), typeof(TopicsChangedHandler)];

        Assert.Equal(
            ["Planning holds user data: LearningGoal", "Planning has a database: PlanningDbContext", "Planning receives events: TopicsChangedHandler"],
            SkeletonRule.InTypes("Planning", types));
    }

    private static IEnumerable<string> InFile(params string[] path) =>
        SkeletonRule.InText(string.Join('/', path), File.ReadAllText(Path.Combine([Repository.Root, .. path])), SkeletonRule.Services);
}