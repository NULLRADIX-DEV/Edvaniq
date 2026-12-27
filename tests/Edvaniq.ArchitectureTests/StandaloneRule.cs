using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Edvaniq.ArchitectureTests;

// A project under src without any reference, only a few others may use it.
internal static class StandaloneRule
{
    public static IEnumerable<string> Violations(string root, string name, Regex mayReference, string who)
    {
        var projects = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(root, file).Replace('\\', '/').Split('/').Any(part => part is "bin" or "obj"))
            .Select(file => (Name: Path.GetFileNameWithoutExtension(file), Project: XDocument.Load(file)))
            .OrderBy(project => project.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var (user, project) in projects)
        {
            if (user == name)
            {
                foreach (var reference in project.Descendants()
                    .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference" or "FrameworkReference"))
                {
                    var include = Path.GetFileName((reference.Attribute("Include")?.Value ?? "").Replace('\\', '/'));
                    yield return $"{name} has the {reference.Name.LocalName} {(include.EndsWith(".csproj", StringComparison.Ordinal) ? include[..^".csproj".Length] : include)}";
                }
            }
            else if (!mayReference.IsMatch(user) && project.Descendants("ProjectReference")
                .Any(reference => Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/')) == name))
            {
                yield return $"{user} references {name}, {who}";
            }
        }
    }
}