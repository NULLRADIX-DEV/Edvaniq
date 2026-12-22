namespace Edvaniq.ArchitectureTests;

public class ClientAiTests
{
    [Fact]
    public void Clients_NeverReachAnAi() => Assert.Empty(ClientAiRule.Violations(Repository.Root));

    [Fact]
    public void DetourOverAnotherProject_IsFound()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Project(root, "Clients", "Edvaniq.Web", """<ProjectReference Include="..\..\Shared\Edvaniq.Between\Edvaniq.Between.csproj" />""");
            Project(root, "Shared", "Edvaniq.Between", """
                <ProjectReference Include="..\Edvaniq.BuildingBlocks.AI\Edvaniq.BuildingBlocks.AI.csproj" /><PackageReference Include="Microsoft.Extensions.AI" />
                """);
            File.WriteAllText(Path.Combine(root, "src", "Clients", "Edvaniq.Web", "appsettings.json"), """{ "Url": "https://openrouter.ai" }""");

            Assert.Equal(
                [
                    "Edvaniq.Web reaches Edvaniq.BuildingBlocks.AI",
                    "Edvaniq.Web reaches Microsoft.Extensions.AI",
                    "src/Clients/Edvaniq.Web/appsettings.json:1 names openrouter",
                ],
                ClientAiRule.Violations(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Project(string root, string area, string name, string references)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "src", area, name)).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".csproj"), $"<Project><ItemGroup>{references}</ItemGroup></Project>");
    }
}