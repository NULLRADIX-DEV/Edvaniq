using System.Diagnostics;

using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #573: the export command as the operator runs it.
public sealed class ExportCommandTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Hostile = "<script>alert('x')</script>";

    // A real process, only that shows what lands on standard output.
    [Fact]
    public async Task Process_WritesOnlyTheZip_AndLogsNoContent()
    {
        var alice = Guid.NewGuid().ToString("D");
        var (front, back) = ($"{Hostile} {Guid.NewGuid():N}", $"Antwort {Guid.NewGuid():N}");
        await service.AddCardAsync(alice, front, back);
        await service.AddCardAsync(Guid.NewGuid().ToString("D"));

        var (exitCode, output, error) = await RunProcessAsync(service.ConnectionString, "export", alice.ToUpperInvariant());

        Assert.True(exitCode == ExportCommand.Ok, error);
        var export = UserExport.Read(output);
        var card = Assert.Single(export.Tables.GetProperty("card").EnumerateArray());
        Assert.Equal(front, card.GetProperty("front").GetString());
        Assert.Equal(back, card.GetProperty("back").GetString());
        Assert.Contains(back, export.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", export.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Exported 1 rows and 0 files of a user", error, StringComparison.Ordinal);
        Assert.All([front, back, alice], value => Assert.DoesNotContain(value, error, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessWithoutADatabase_Fails_AndWritesNothing()
    {
        var (exitCode, output, error) = await RunProcessAsync("Server=127.0.0.1;Port=1;Database=unused;Uid=test;Pwd=test", "export", $"{Guid.NewGuid()}");

        Assert.Equal(ExportCommand.Failed, exitCode);
        Assert.Empty(output);
        Assert.Contains("The export failed and is incomplete", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("export")]
    [InlineData("export", "alice@example.org")]
    [InlineData("export", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "more")]
    public void OtherArguments_PrintTheUsage(params string[] args)
    {
        using var output = new MemoryStream();
        using var error = new StringWriter();

        Assert.Equal(ExportCommand.Invalid, ExportCommand.Run(service.Services, args, output, error));

        Assert.Empty(output.ToArray());
        Assert.StartsWith("Usage: export <user id>", error.ToString(), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, byte[] Output, string Error)> RunProcessAsync(string connectionString, params string[] args)
    {
        var assembly = typeof(ReportCommand).Assembly.Location;
        var start = new ProcessStartInfo("dotnet", [assembly, .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(assembly)!,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment[$"ConnectionStrings__{InfrastructureExtensions.DatabaseName}"] = connectionString;
        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.StandardOutput.BaseStream.CopyToAsync(output, TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, output.ToArray(), await error);
    }
}