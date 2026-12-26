using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// Edvaniq.SharedKernel holds only domain rules the spec fixes for all services alike, such as the study day. So it
// depends on nothing, neither a project nor a package, and only the Domain of a service and the ServiceDefaults (for
// the check at startup) reference it.
internal static partial class SharedKernelRule
{
    public const string Name = "Edvaniq.SharedKernel";

    public static IEnumerable<string> Violations(string root) =>
        StandaloneRule.Violations(root, Name, MayReference(), "only a Domain and the ServiceDefaults may");

    [GeneratedRegex(@"^(Edvaniq\.Services\.[A-Za-z0-9]+\.Domain|Edvaniq\.ServiceDefaults)$")]
    private static partial Regex MayReference();
}