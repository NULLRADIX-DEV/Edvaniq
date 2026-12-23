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

    [Fact]
    public void NameInThePrivacyNotice_IsAllowed() =>
        Assert.Empty(ViolationsWith("Privacy.razor", "<p>Der KI-Dienst ist OpenRouter in den USA, das Modell führt DeepInfra aus.</p>\n<p>Mehr weiß OpenRouter.</p>"));

    [Theory]
    [InlineData("Privacy.razor", "OpenRouter, https://openrouter.ai", "openrouter")]
    [InlineData("Privacy.razor", "https://OpenRouter.ai", "OpenRouter")]
    [InlineData("Privacy.razor", "OpenRouter.ai", "OpenRouter")]
    [InlineData("Privacy.razor", "api.deepinfra.com", "deepinfra")]
    [InlineData("Privacy.razor", "api.DeepInfra.com", "DeepInfra")]
    [InlineData("Privacy.razor", "OpenAI", "OpenAI")]
    [InlineData("Terms.razor", "OpenRouter", "OpenRouter")]
    [InlineData("Terms.razor", "DeepInfra", "DeepInfra")]
    public void AddressInTheNotice_OrNameElsewhere_IsFound(string page, string text, string named) =>
        Assert.Equal([$"src/Clients/Edvaniq.Client.UI/Pages/{page}:1 names {named}"], ViolationsWith(page, $"<p>{text}</p>"));

    private static List<string> ViolationsWith(string page, string content)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Project(root, "Clients", "Edvaniq.Client.UI", "");
            var pages = Directory.CreateDirectory(Path.Combine(root, "src", "Clients", "Edvaniq.Client.UI", "Pages")).FullName;
            File.WriteAllText(Path.Combine(pages, page), content);
            return [.. ClientAiRule.Violations(root)];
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