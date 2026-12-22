using System.Diagnostics;
using System.Text.Json;

namespace Edvaniq.ArchitectureTests;

// #429: which deploy decides whether a commit may get its tag
public class StandProofTests
{
    private const string Production = "  DEPLOY_ENVIRONMENT: production";
    private const string Passed = "Walkthrough passed";

    private static readonly string Commit = new('a', 40);
    private static readonly string Other = new('b', 40);

    [Fact]
    public async Task GreenDeploy_IsProof() => await ProvenAsync(Job(1, Green(Commit)));

    [Fact]
    public async Task LaterRollbackToAnotherCommit_ChangesNothing()
    {
        Deploy[] deploys = [Job(1, Green(Commit)), Job(2, [$"Deployed {Other}", $"Previous release: {Commit}", Production, Passed])];

        await ProvenAsync(deploys);
        await ProvenAsync(deploys, Other);
    }

    [Fact]
    public async Task AutomaticRollback_ProvesNeitherCommit()
    {
        var deploy = Job(1, [$"Deployed {Commit}", $"Previous release: {Other}", Production, $"Deployed {Other}", Passed], conclusion: "failure");

        await RefusedAsync("is red", [deploy]);
        await RefusedAsync("is red", [Job(0, Green(Other)), deploy], Other);
    }

    [Fact]
    public async Task OnlyTheLatestDeployOfTheCommit_Counts()
    {
        await RefusedAsync("is red", [Job(1, Green(Commit)), Job(2, [$"Deployed {Commit}", Production], conclusion: "failure")]);
        await ProvenAsync([Job(2, Green(Commit)), Job(1, [$"Deployed {Commit}", Production], conclusion: "failure")]);
    }

    [Fact]
    public async Task WalkthroughOfAnotherCommit_IsNoProof() =>
        await RefusedAsync("no passed walkthrough", [Job(1, [$"Deployed {Commit}", Production, $"Deployed {Other}", Passed])]);

    [Fact]
    public async Task SourceOfTheWorkflowInTheLog_IsNoProof() =>
        await RefusedAsync("no passed walkthrough", [Job(1, [$"Deployed {Commit}", Production, "\u001b[36;1m  echo \"Walkthrough passed\"\u001b[0m"])]);

    [Theory]
    [InlineData("##[warning]Smoke account of a could not be removed")]
    [InlineData("##[warning]Smoke account could not be removed")]
    public async Task SmokeAccountLeftBehind_IsRefused(string warning) =>
        await RefusedAsync("left a smoke account behind", [Job(1, [.. Green(Commit), warning])]);

    [Fact]
    public async Task OtherEnvironment_DoesNotCount()
    {
        var demo = Job(2, [$"Deployed {Commit}", "  DEPLOY_ENVIRONMENT: demo", Passed]);

        await RefusedAsync("never rolled out", [demo]);
        await ProvenAsync([Job(1, Green(Commit)), demo]);
    }

    [Fact]
    public async Task MissingLog_IsRefused_UnlessTheServerWasNeverReached()
    {
        await RefusedAsync("can't be read", [Job(1, Green(Commit)), Job(2, null)]);
        await ProvenAsync([Job(1, Green(Commit)), Job(2, null, conclusion: "cancelled", deploy: null)]);
        await ProvenAsync([Job(1, null), Job(2, Green(Commit))]);
    }

    [Fact]
    public async Task RunningDeploy_IsRefused() =>
        await RefusedAsync("still running", [Job(1, Green(Commit)), Job(2, null, conclusion: null, deploy: null, status: "in_progress")]);

    [Fact]
    public async Task UnknownCommit_IsRefused() => await RefusedAsync("never rolled out", [Job(1, Green(Other))]);

    private static string[] Green(string commit) => [$"Deployed {commit}", Production, Passed];

    private static Deploy Job(int day, string[]? log, string? conclusion = "success", string? deploy = "success", string status = "completed") =>
        new(day, log, conclusion, deploy, status);

    private static async Task ProvenAsync(params Deploy[] deploys) => await ProvenAsync(deploys, Commit);

    private static async Task ProvenAsync(Deploy[] deploys, string commit)
    {
        var (exitCode, output) = await CheckAsync(deploys, commit);
        Assert.True(exitCode == 0, output);
    }

    private static async Task RefusedAsync(string reason, Deploy[] deploys, string? commit = null)
    {
        var (exitCode, output) = await CheckAsync(deploys, commit ?? Commit);
        Assert.Equal(1, exitCode);
        Assert.Contains(reason, output, StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Output)> CheckAsync(Deploy[] deploys, string commit)
    {
        var python = await PythonAsync();
        var folder = Directory.CreateTempSubdirectory("edvaniq-stand-");
        try
        {
            var logs = folder.CreateSubdirectory("logs");
            var jobs = new List<string>();
            foreach (var deploy in deploys)
            {
                var startedAt = $"2026-12-{deploy.Day + 1:00}T10:00:00Z";
                jobs.Add(JsonSerializer.Serialize(new { id = deploy.Day, status = deploy.Status, conclusion = deploy.Conclusion, started_at = startedAt, deploy = deploy.Step }));
                if (deploy.Log is not null)
                {
                    await File.WriteAllLinesAsync(
                        Path.Combine(logs.FullName, $"{deploy.Day}.txt"),
                        deploy.Log.Select(line => $"2026-12-{deploy.Day + 1:00}T10:01:00.1234567Z {line}"),
                        TestContext.Current.CancellationToken);
                }
            }

            await File.WriteAllLinesAsync(Path.Combine(folder.FullName, "jobs.jsonl"), jobs, TestContext.Current.CancellationToken);
            return await RunAsync(python, Path.Combine(Repository.Root, "deploy", "stand_proof.py"), commit, folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // python3 on Windows is often only a link to the store
    private static async Task<string> PythonAsync()
    {
        foreach (var name in new[] { "python3", "python" })
        {
            try
            {
                if ((await RunAsync(name, "--version")).ExitCode == 0)
                {
                    return name;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed, try the next name
            }
        }

        Assert.False(Environment.GetEnvironmentVariable("CI") == "true", "The CI has no Python for the proof check.");
        Assert.Skip("no Python on this machine");
        return "";
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string file, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await error);
    }

    private sealed record Deploy(int Day, string[]? Log, string? Conclusion, string? Step, string Status);
}