using Edvaniq.BuildingBlocks.Domain;

using Microsoft.Extensions.Configuration;

namespace Edvaniq.ArchitectureTests;

// #535: a service that deletes users but isn't asked would never be missed.
public sealed class DeletionServicesTests
{
    [Fact]
    public void IdentityAsks_EveryServiceThatDeletesUsers()
    {
        var handling = ServicesWith("*.Infrastructure", "AddIntegrationEventHandler<UserDeleted,");

        Assert.NotEmpty(handling);
        Assert.Equal(handling, Asked().Keys.Order(StringComparer.Ordinal));
    }

    // #544: a service missing in both lists above would keep its data unnoticed
    [Fact]
    public void EveryServiceWithUserData_DeletesUsers()
    {
        var owning = ServiceProject.ReadAll(Repository.Root)
            .Where(project => project.Load() is { } assembly && HasUserData(assembly.GetTypes()))
            .Select(project => project.Service.ToLowerInvariant())
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Equal(owning, ServicesWith("*.Infrastructure", "AddIntegrationEventHandler<UserDeleted,"));
    }

    [Fact]
    public void EveryServiceIdentityAsks_HasTheEndpoint() =>
        Assert.Equal(Asked().Keys.Order(StringComparer.Ordinal), ServicesWith("*.Api", "app.MapDeletedUserStatus();"));

    [Fact]
    public void EveryServiceIdentityAsks_IsAskedAtItsOwnAddress() =>
        Assert.All(Asked(), service => Assert.Equal($"https+http://{service.Key}-api", service.Value));

    [Fact]
    public void EveryServiceIdentityAsks_IsAReceiverInTheCatalog()
    {
        var receivers = EventCatalogRule.Pairs(File.ReadAllText(Path.Combine(Repository.Root, "docs", "spec", "events.md")))
            .Where(pair => pair.Event == "UserDeleted")
            .Select(pair => pair.Consumer.ToLowerInvariant())
            .ToList();

        Assert.All(Asked().Keys, service => Assert.Contains(service, receivers));
    }

    private static bool HasUserData(IEnumerable<Type> types) =>
        DesignTimeContexts.Find(types).Create.Any(create =>
        {
            using var context = create();
            return context.Model.GetEntityTypes().Any(entity => typeof(IOwnedByUser).IsAssignableFrom(entity.ClrType));
        });

    private static Dictionary<string, string?> Asked() =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Repository.Root, "src", "Services", "Identity", "Edvaniq.Services.Identity.Api", "appsettings.json"))
            .Build()
            .GetSection("Deletion:Services")
            .GetChildren()
            .ToDictionary(service => service.Key, service => service.Value);

    private static List<string> ServicesWith(string projects, string code) =>
        [.. Directory.EnumerateDirectories(Path.Combine(Repository.Root, "src", "Services"))
            .Where(service => Directory.EnumerateDirectories(service, projects)
                .SelectMany(project => Directory.EnumerateFiles(project, "*.cs"))
                .Any(file => File.ReadAllText(file).Contains(code, StringComparison.Ordinal)))
            .Select(service => Path.GetFileName(service).ToLowerInvariant())
            .Order(StringComparer.Ordinal)];
}