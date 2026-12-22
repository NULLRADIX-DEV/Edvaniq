using Edvaniq.Testing;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// Open endpoints hold no user's data, each one with a user's token is listed with its proof
public sealed class IsolationTests
{
    internal static IsolationCheck Check() => new IsolationCheck().Exempt(
        "POST",
        "/accounts/password",
        "Changes the password of the account the token names, the request names no account.",
        nameof(PasswordChangeTests.Subject_DecidesTheAccount_NotTheBody)).Exempt(
        "POST",
        "/accounts/deletion",
        "Deletes the account the token names, the request names no account.",
        nameof(AccountDeletionTests.Subject_DecidesTheAccount_NotTheBody)).Exempt(
        "GET",
        "/accounts/me",
        "Names only the pseudonym of the account the token names, the request names no account.",
        nameof(ProfileTests.Subject_DecidesTheAccount));

    [Fact]
    public async Task EveryEndpoint_IsInTheCheck()
    {
        await using var identity = new IdentityFactory();

        Check().AssertCovers(identity.Services);
    }

    // The proof for the endpoints to come: one for a user's token that the list doesn't name fails it.
    [Fact]
    public async Task NewEndpoint_FailsTheCheckUntilItIsListed()
    {
        await using var identity = new IdentityFactory();
        await using var withMore = identity.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, UnlistedEndpoint>()));

        var error = Assert.Throws<IsolationCheckException>(() => Check().AssertCovers(withMore.Services));

        Assert.Contains("GET /profile", error.Message, StringComparison.Ordinal);
    }

    // Any endpoint for a user's token that the list doesn't name.
    private sealed class UnlistedEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapGet("/profile", () => Results.Ok()));
        };
    }
}