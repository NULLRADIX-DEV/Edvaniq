using System.Text.RegularExpressions;

namespace Edvaniq.ArchitectureTests;

// Edvaniq.Provenance says where an export comes from, for those who write, sign and check one.
internal static partial class ProvenanceRule
{
    public const string Name = "Edvaniq.Provenance";
    public const string Signer = "Edvaniq.Services.Identity.Api";

    public static IEnumerable<string> Violations(string root) =>
        StandaloneRule.Violations(root, Name, MayReference(), "only the export, Identity and Client.Core may");

    [GeneratedRegex(@"^(Edvaniq\.BuildingBlocks\.Infrastructure|Edvaniq\.Services\.Identity\.Api|Edvaniq\.Client\.Core)$")]
    private static partial Regex MayReference();
}