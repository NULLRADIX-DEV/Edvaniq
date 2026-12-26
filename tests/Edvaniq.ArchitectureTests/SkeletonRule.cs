using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.ArchitectureTests;

// #595: a skeleton service exists as projects only, it runs nowhere and holds no data
internal static class SkeletonRule
{
    // Building one for real takes it off this list in the same pull request
    public static readonly IReadOnlyList<string> Services = ["Analytics", "Gamification", "Notifications", "Tutor"];

    // Any mention counts: a process, an image, an env file, a database, a route or an address
    public static IEnumerable<string> InText(string file, string text, IEnumerable<string> services) =>
        from service in services
        from match in Mention(service).Matches(text)
        select $"{file}:{text.AsSpan(0, match.Index).Count('\n') + 1} mentions {service}";

    public static IEnumerable<string> InResources(IEnumerable<string> resources, IEnumerable<string> services) =>
        from service in services
        from resource in resources
        where Mention(service).IsMatch(resource)
        select $"the AppHost starts {resource} of {service}";

    public static IEnumerable<string> InTypes(string project, IEnumerable<Type> types)
    {
        foreach (var type in types.Where(type => !type.IsAbstract).OrderBy(type => type.Name, StringComparer.Ordinal))
        {
            if (typeof(DbContext).IsAssignableFrom(type))
            {
                yield return $"{project} has a database: {type.Name}";
            }

            if (typeof(IOwnedByUser).IsAssignableFrom(type))
            {
                yield return $"{project} holds user data: {type.Name}";
            }

            if (type.GetInterfaces().Any(face => face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>)))
            {
                yield return $"{project} receives events: {type.Name}";
            }
        }
    }

    // The name on its own or as <name>db, never as a part of another word
    private static Regex Mention(string service) =>
        new($"(?<![a-z]){service}(db)?(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}