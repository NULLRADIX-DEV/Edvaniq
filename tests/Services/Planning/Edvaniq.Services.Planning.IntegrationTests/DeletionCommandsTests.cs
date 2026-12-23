using System.Diagnostics;

using Edvaniq.Services.Planning.Api;
using Edvaniq.Services.Planning.Domain;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Planning.IntegrationTests;

// #546, #1243: two commands share the word deletions, only the real Program shows which one answers.
public sealed class DeletionCommandsTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime DeletedAt = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListExportAndRepeat_EachReachTheirOwnCommand()
    {
        var goal = DeletedLearningGoal.Of($"alice-{Guid.NewGuid():N}", Guid.NewGuid(), DeletedAt);
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlanningDbContext>();
            db.DeletedLearningGoals.Add(goal);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var list = await RunAsync("", "deletions", "list");
        var export = await RunAsync("", "deletions", "export");
        var repeat = await RunAsync(export, "deletions", "repeat", "--dry-run");

        Assert.Equal([$"{goal.LearningGoalId:D} deleted 2026-12-01 08:00Z", "  content open", "  knowledge open"], Lines(list));
        Assert.Contains($"\"key\":\"{goal.LearningGoalId:D}\"", export, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"end\"", Lines(export)[^1], StringComparison.Ordinal);
        Assert.Contains("learning-goal: 1 listed, 0 to delete, 0 without a choice", Lines(repeat));
    }

    private static string[] Lines(string output) => output.TrimEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd()).ToArray();

    private async Task<string> RunAsync(string input, params string[] args)
    {
        var assembly = typeof(DeletionCommand).Assembly.Location;
        var start = new ProcessStartInfo("dotnet", [assembly, .. args])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(assembly)!,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["Authentication__Schemes__Bearer__ValidIssuer"] = TestTokens.Issuer;
        start.Environment[$"ConnectionStrings__{InfrastructureExtensions.DatabaseName}"] = service.ConnectionString;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, await error);
        return await output;
    }
}
