using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// #546: every service gets the whole list, an unknown kind would stop it mid restore.
public sealed partial class DeletionKindsTests
{
    [Fact]
    public void EveryServiceWithUserData_KnowsEveryKind()
    {
        var services = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Services"), "InfrastructureExtensions.cs", SearchOption.AllDirectories)
            .Select(file => (Name: ServiceKey().Match(File.ReadAllText(file)).Groups[1].Value, Kinds: KindsIn(File.ReadAllText(file))))
            .Where(service => service.Kinds.Count > 0)
            .ToList();
        var all = services.SelectMany(service => service.Kinds).Distinct().ToList();

        Assert.Equal(7, services.Count);
        Assert.Equal(["document", "learning-goal", "topic", "user"], all.Order(StringComparer.Ordinal));
        Assert.Empty(services.SelectMany(service => all.Except(service.Kinds).Select(kind => $"{service.Name} {kind}")));
    }

    private static HashSet<string> KindsIn(string code) =>
    [
        .. Repeated().Matches(code).Select(match => match.Groups[1].Value),
        .. Elsewhere().Matches(code).SelectMany(match => Literal().Matches(match.Value)).Select(match => match.Groups[1].Value),
        .. code.Contains("AddUserDeletion<", StringComparison.Ordinal) || code.Contains("DeletedUsersKind", StringComparison.Ordinal) ? ["user"] : (string[])[],
    ];

    [GeneratedRegex("""ServiceKey = "(\w+)";""")]
    private static partial Regex ServiceKey();

    [GeneratedRegex("""AddDeletionReplay<\w+>\("([^"]+)"\)""")]
    private static partial Regex Repeated();

    [GeneratedRegex("""AddDeletionsElsewhere\([^)]*\)""")]
    private static partial Regex Elsewhere();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex Literal();
}