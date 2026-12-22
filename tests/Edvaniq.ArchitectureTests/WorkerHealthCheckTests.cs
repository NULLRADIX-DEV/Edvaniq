using System.Diagnostics;
using System.Text.RegularExpressions;

using Edvaniq.Services.Content.Infrastructure;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Edvaniq.ArchitectureTests;

// Runs the worker health check from compose.yml in bash against a beat the real sweep wrote
public sealed partial class WorkerHealthCheckTests
{
    private const string BeatPath = "/tmp/content-worker-alive";

    [Fact]
    public async Task FreshBeat_IsHealthy() =>
        Assert.Equal(0, await CheckAsync(await BeatAsync(DateTimeOffset.UtcNow)));

    [Fact]
    public async Task BeatOlderThanFiveMinutes_IsUnhealthy() =>
        Assert.NotEqual(0, await CheckAsync(await BeatAsync(DateTimeOffset.UtcNow.AddMinutes(-6))));

    [Fact]
    public async Task MissingBeat_IsUnhealthy() =>
        Assert.NotEqual(0, await CheckAsync(Path.Combine(Path.GetTempPath(), $"alive-{Guid.NewGuid():N}")));

    [Fact]
    public async Task EmptyBeat_IsUnhealthy()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alive-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(file, "", TestContext.Current.CancellationToken);
        Assert.NotEqual(0, await CheckAsync(file));
    }

    private static async Task<string> BeatAsync(DateTimeOffset now)
    {
        var file = Path.Combine(Path.GetTempPath(), $"alive-{Guid.NewGuid():N}");
        var options = Options.Create(new AnalysisOptions { SweepInterval = TimeSpan.FromMinutes(1) });
        var broken = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        using var sweep = new StuckAnalysisSweep(broken, options, new FixedTime(now), NullLogger<StuckAnalysisSweep>.Instance)
        {
            HeartbeatFile = file,
        };
        await sweep.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 200 && !File.Exists(file); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        await sweep.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(File.Exists(file), "the sweep wrote no beat");
        return file;
    }

    private static async Task<int> CheckAsync(string file)
    {
        var bash = Bash();
        if (bash is null)
        {
            Assert.Skip("no bash on this machine");
        }

        var compose = File.ReadAllText(Path.Combine(Repository.Root, "deploy", "compose.yml")).ReplaceLineEndings("\n");
        var command = HealthCommand().Match(WorkerConsumerRule.ComposeBlockOf(compose, "content-worker")).Groups[1].Value;
        Assert.Contains(BeatPath, command, StringComparison.Ordinal);

        var start = new ProcessStartInfo(bash) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(command.Replace(BeatPath, file.Replace('\\', '/'), StringComparison.Ordinal));
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        File.Delete(file);
        return process.ExitCode;
    }

    // Git's bash on Windows, the one in System32 would start WSL
    private static string? Bash() =>
        OperatingSystem.IsWindows()
            ? new[] { @"C:\Program Files\Git\bin\bash.exe" }.FirstOrDefault(File.Exists)
            : "bash";

    [GeneratedRegex("""test: \["CMD", "bash", "-c", "(.*)"\]""")]
    private static partial Regex HealthCommand();

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}