using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Edvaniq.ArchitectureTests;

// Only the backend talks to an AI, a client must not even reach one through another project.
internal static partial class ClientAiRule
{
    private const string PrivacyNotice = "src/Clients/Edvaniq.Client.UI/Pages/Privacy.razor";

    public static IEnumerable<string> Violations(string root)
    {
        var projects = Files(root, "src", "*.csproj").ToDictionary(file => Path.GetFileNameWithoutExtension(file)!, XDocument.Load);
        var clients = Files(root, Path.Combine("src", "Clients"), "*.csproj").Select(file => Path.GetFileNameWithoutExtension(file)!).ToList();
        if (clients.Count == 0)
        {
            yield return "src/Clients has no projects";
        }

        foreach (var client in clients.Order(StringComparer.Ordinal))
        {
            foreach (var name in Reach(client, projects).Where(name => Backend().IsMatch(name)))
            {
                yield return $"{client} reaches {name}";
            }
        }

        foreach (var file in Files(root, Path.Combine("src", "Clients"), "*").Where(file => Text().IsMatch(file)))
        {
            var path = Path.GetRelativePath(root, file).Replace('\\', '/');
            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = path == PrivacyNotice ? RecipientName().Replace(lines[index], "") : lines[index];
                if (Provider().Match(line) is { Success: true } match)
                {
                    yield return $"{path}:{index + 1} names {match.Value}";
                }
            }
        }
    }

    private static IEnumerable<string> Files(string root, string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(root, folder), pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(root, file).Split('/', '\\').Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal);

    // Projects and packages, also through other projects.
    private static HashSet<string> Reach(string start, Dictionary<string, XDocument> projects)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var open = new Queue<string>([start]);
        while (open.TryDequeue(out var name))
        {
            if (!projects.TryGetValue(name, out var project))
            {
                continue;
            }

            foreach (var reference in project.Descendants().Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference"))
            {
                var include = Path.GetFileName((reference.Attribute("Include")?.Value ?? "").Replace('\\', '/'));
                var target = include.EndsWith(".csproj", StringComparison.Ordinal) ? include[..^".csproj".Length] : include;
                if (reached.Add(target))
                {
                    open.Enqueue(target);
                }
            }
        }

        return reached;
    }

    [GeneratedRegex(@"^Edvaniq\.(BuildingBlocks\.AI|Services\.)|(^|\.)AI(\.|$)|OpenAI|Anthropic|Mistral|SemanticKernel", RegexOptions.IgnoreCase)]
    private static partial Regex Backend();

    [GeneratedRegex(@"openrouter|deepinfra|deepseek|openai|anthropic|mistral|IChatClient|\bAi:|\bAi__|\bapi[_-]?key\b", RegexOptions.IgnoreCase)]
    private static partial Regex Provider();

    // The privacy notice has to name who gets the data, an address stays forbidden there too.
    [GeneratedRegex(@"(?<![\w./:@-])(OpenRouter|DeepInfra)(?![\w/:@-]|\.\w)")]
    private static partial Regex RecipientName();

    [GeneratedRegex(@"\.(cs|razor|js|json|html|csproj|xml|plist|props)$")]
    private static partial Regex Text();
}