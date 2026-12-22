namespace Edvaniq.ArchitectureTests;

// the web host's cookies are Secure, locally it runs over HTTPS like on the server
public class WebEndpointTests
{
    [Fact]
    public async Task Web_RunsOverHttps_AndMailsLinkThere()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Edvaniq_AppHost>(cancellationToken);
        await using var app = await builder.BuildAsync(cancellationToken);
        var executionContext = app.Services.GetRequiredService<DistributedApplicationExecutionContext>();
        var projects = builder.Resources.OfType<ProjectResource>().ToList();

        var web = projects.Single(project => project.Name == "web");
        Assert.Contains(web.Annotations.OfType<EndpointAnnotation>(), endpoint => endpoint.UriScheme == "https");

        var identity = projects.Single(project => project.Name == "identity-api");
        var variables = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(executionContext, identity, variables, cancellationToken);
        foreach (var annotation in identity.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        var link = Assert.IsType<EndpointReference>(variables["Mail__PublicBaseUrl"]);
        Assert.Equal("web", link.Resource.Name);
        Assert.Equal("https", link.EndpointName);
    }
}