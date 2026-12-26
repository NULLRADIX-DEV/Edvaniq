using System.Net;

using Edvaniq.Services.ServiceName.Domain;
using Edvaniq.Services.ServiceName.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.ServiceName.IntegrationTests;

// The harness switches the warm-up off, only this class needs it.
public sealed class WarmUpTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task WarmUp_RunsBeforeHealthy_AndLeavesEveryTableAsItIs()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceNameDbContext>();
            db.Add(new ExampleItem($"alice-{Guid.NewGuid():N}", "Hallo"));
            await db.SaveChangesAsync(cancellationToken);
        }

        var before = Checksums();
        await using var warm = service.WithWebHostBuilder(builder => builder.UseSetting("WarmUp:Enabled", "true"));
        using var client = warm.CreateClient();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (await client.GetAsync("/health", cancellationToken) is { StatusCode: not HttpStatusCode.OK })
        {
            Assert.True(DateTime.UtcNow < deadline, "The service did not become healthy.");
            await Task.Delay(50, cancellationToken);
        }

        Assert.NotEmpty(service.Logs.Containing("FROM `deleted_users`"));
        Assert.StartsWith("Warm-up queries done", Assert.Single(service.Logs.Entries, entry => entry.Category.EndsWith(".WarmUp", StringComparison.Ordinal)).Message);
        Assert.Equal(before, Checksums());
    }

    private IReadOnlyDictionary<string, long> Checksums()
    {
        using var scope = service.Services.CreateScope();
        return TableChecksums.Of(scope.ServiceProvider.GetRequiredService<ServiceNameDbContext>());
    }
}