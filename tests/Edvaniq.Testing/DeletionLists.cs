using Edvaniq.BuildingBlocks.Web;

namespace Edvaniq.Testing;

// The operator's list of deletions, like the commands on the server read and write it.
public static class DeletionLists
{
    public static async Task<string> ExportAsync(IServiceProvider services)
    {
        var (exitCode, output, error) = await RunAsync(services, "", "export");
        return exitCode == DeletionListCommand.Ok ? output : throw new InvalidOperationException(error);
    }

    // The lines the command prints, one per kind.
    public static async Task<string[]> RepeatAsync(IServiceProvider services, string list, bool dryRun = false)
    {
        string[] options = dryRun ? [DeletionListCommand.DryRunOption] : [];
        var (exitCode, output, error) = await RunAsync(services, list, ["repeat", .. options]);
        return exitCode != DeletionListCommand.Ok
            ? throw new InvalidOperationException(error)
            : output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        IServiceProvider services, string input, params string[] command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await DeletionListCommand.RunAsync(services, ["deletions", .. command], new StringReader(input), output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    // A list as another service would have exported it.
    public static string Of(params (string Kind, string Key, DateTime DeletedAt, bool? Choice)[] entries) =>
        string.Concat(entries.Select(entry =>
            $"{{\"kind\":\"{entry.Kind}\",\"key\":\"{entry.Key}\",\"deletedAt\":\"{entry.DeletedAt:O}\"{Choice(entry.Choice)}}}\n"))
        + $"{{\"kind\":\"end\",\"count\":{entries.Length}}}\n";

    private static string Choice(bool? choice) => choice is { } value ? $",\"choice\":{(value ? "true" : "false")}" : "";
}