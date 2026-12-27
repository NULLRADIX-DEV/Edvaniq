using System.Diagnostics;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Edvaniq.EventFlowTests;

// #617: a hanging app must not use up the time the workflow needs for the rollback.
public sealed class SmokeTestLimitTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HangingPage_StopsTheScript() =>
        await StopsAsync(limit: 3, lastStep: "page and ping", app => app.MapFallback(HangAsync));

    [Fact]
    public async Task HangingWalkthrough_StopsTheScript_AndNamesTheStep() =>
        await StopsAsync(limit: 15, lastStep: "goal", app =>
        {
            app.MapGet("/", () => "_framework/blazor.web.js");
            app.MapPost("/session", () => Results.NoContent());
            app.MapPost("/api/planning/ping", () => Results.Json(new { id = 1, pingedAt = "2026-12-27T00:00:00Z" }));
            app.MapPost("/session/login", () => Results.NoContent());
            app.MapFallback(HangAsync);
        });

    private static Task HangAsync(HttpContext context) => Task.Delay(Timeout.Infinite, context.RequestAborted);

    private static async Task StopsAsync(int limit, string lastStep, Action<IEndpointRouteBuilder> map)
    {
        await SmokeTestScriptTests.NeedsShellAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        map(app);
        await app.StartAsync(Cancel);

        var start = SmokeTestScriptTests.Bash(Path.Combine(SmokeTestScriptTests.Root(), "deploy", "smoke-test.sh"));
        start.Environment["SMOKE_BASE_URL"] = app.Urls.Single();
        start.Environment["SMOKE_LIMIT"] = $"{limit}";
        start.Environment["SMOKE_ACCOUNT"] = "smoke-0123456789";
        start.Environment["SMOKE_PASSWORD"] = "only-for-this-test";
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(Cancel);
            var error = process.StandardError.ReadToEndAsync(Cancel);
            await process.WaitForExitAsync(Cancel).WaitAsync(TimeSpan.FromSeconds(limit + 30), Cancel);
            var text = await output + await error;

            Assert.True(process.ExitCode == 1, text);
            Assert.Contains($"::error::Smoke test stopped after {limit} s, last step: {lastStep}", text, StringComparison.Ordinal);
            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(limit - 1), $"Ended after {clock.Elapsed}. {text}");
            Assert.DoesNotContain("only-for-this-test", text, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}