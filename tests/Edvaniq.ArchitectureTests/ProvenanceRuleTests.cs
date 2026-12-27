namespace Edvaniq.ArchitectureTests;

public class ProvenanceRuleTests
{
    [Fact]
    public void Provenance_DependsOnNothing_AndOnlyTheExportItsSignerAndItsCheckUseIt() =>
        Rules.AssertNone(ProvenanceRule.Violations(Repository.Root), "The rule for Edvaniq.Provenance");

    [Fact]
    public void ProvenanceWithReferencesOrOtherUsers_IsReported()
    {
        const string Use = """<ProjectReference Include="..\..\Provenance\Edvaniq.Provenance\Edvaniq.Provenance.csproj" />""";
        var root = Directory.CreateTempSubdirectory("edvaniq-architecture-").FullName;
        try
        {
            Write(root, "Edvaniq.Provenance", """<PackageReference Include="Some.Package" />""");
            Write(root, "Edvaniq.BuildingBlocks.Infrastructure", Use);
            Write(root, "Edvaniq.Services.Identity.Api", Use);
            Write(root, "Edvaniq.Client.Core", Use);
            Write(root, "Edvaniq.Services.Content.Api", Use);
            Write(root, "Edvaniq.Client.UI", Use);

            Assert.Equal(
                [
                    "Edvaniq.Client.UI references Edvaniq.Provenance, only the export, Identity and Client.Core may",
                    "Edvaniq.Provenance has the PackageReference Some.Package",
                    "Edvaniq.Services.Content.Api references Edvaniq.Provenance, only the export, Identity and Client.Core may",
                ],
                ProvenanceRule.Violations(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The layers know one exception, the Api that signs.
    [Fact]
    public void OnlyTheApiOfIdentity_MayReferenceItAmongTheServices()
    {
        using var services = new FakeServices()
            .Project("Content", "Edvaniq.Services.Content.Api", ProvenanceRule.Name)
            .Project("Identity", "Edvaniq.Services.Identity.Api", ProvenanceRule.Name)
            .Project("Identity", "Edvaniq.Services.Identity.Infrastructure", ProvenanceRule.Name);

        Assert.Equal(
            [
                "Edvaniq.Services.Content.Api (Api) references Edvaniq.Provenance",
                "Edvaniq.Services.Identity.Infrastructure (Infrastructure) references Edvaniq.Provenance",
            ],
            LayerRule.Violations(services.Read()));
    }

    private static void Write(string root, string name, string item)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "src", name)).FullName;
        File.WriteAllText(Path.Combine(folder, $"{name}.csproj"), $"<Project><ItemGroup>{item}</ItemGroup></Project>");
    }
}