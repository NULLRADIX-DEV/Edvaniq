using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #255: GET /accounts/me names the pseudonym of the token's account and nothing else.
public sealed class ProfileTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private const string Path = "/accounts/me";
    private static readonly string Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    [Fact]
    public async Task OwnProfile_NamesOnlyThePseudonym()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await AddUserAsync(identity, "Lernfuchs");

        using var response = await GetAsync(identity, await LoginTokenAsync(identity, email));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(["name"], body.EnumerateObject().Select(property => property.Name));
        Assert.Equal("Lernfuchs", body.GetProperty("name").GetString());
        var text = body.GetRawText();
        Assert.DoesNotContain(email, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2001", text, StringComparison.Ordinal);
    }

    // Two users, each sees only their own name, whatever the request says about the other.
    [Fact]
    public async Task Subject_DecidesTheAccount()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var anna = await AddUserAsync(identity, "Anna");
        var otto = await AddUserAsync(identity, "Otto");
        var ottoId = await IdOfAsync(identity, otto);

        using var client = PasswordChangeTests.ClientWith(identity, await LoginTokenAsync(identity, anna));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Path}?id={ottoId}&sub={ottoId}&email={Uri.EscapeDataString(otto)}")
        {
            Content = JsonContent.Create(new { id = ottoId, sub = ottoId, email = otto }),
        };
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Anna", await NameOfAsync(response));
        using var other = await GetAsync(identity, await LoginTokenAsync(identity, otto));
        Assert.Equal("Otto", await NameOfAsync(other));
    }

    [Fact]
    public async Task TeamAccount_GetsItsName()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var (exitCode, _, error) = await identity.SetAccountAsync("profil-team", Password);
        Assert.True(exitCode == 0, error);

        using var response = await GetAsync(identity, await LoginTokenAsync(identity, "profil-team"));

        Assert.Equal("profil-team", await NameOfAsync(response));
    }

    // The client escapes it, the endpoint hands the text over as it is.
    [Fact]
    public async Task Markup_ComesBackAsText()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await AddUserAsync(identity, "<b>Fuchs</b>");

        using var response = await GetAsync(identity, await LoginTokenAsync(identity, email));

        Assert.Equal("<b>Fuchs</b>", await NameOfAsync(response));
    }

    [Fact]
    public async Task AccountThatIsGone_IsNotFound()
    {
        await using var identity = new IdentityFactory(connectionString: database.ConnectionString);
        var email = await AddUserAsync(identity, "Weg");
        var token = await LoginTokenAsync(identity, email);
        var id = await IdOfAsync(identity, email);
        using (var scope = identity.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Accounts.Where(account => account.Id == id).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        using var response = await GetAsync(identity, token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("account_not_found", problem.GetProperty("code").GetString());
    }

    internal static Task<HttpResponseMessage> GetAsync(IdentityFactory identity, string? token) =>
        PasswordChangeTests.ClientWith(identity, token).GetAsync(Path, TestContext.Current.CancellationToken);

    private static async Task<string?> NameOfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return body.GetProperty("name").GetString();
    }

    private static async Task<string> AddUserAsync(IdentityFactory identity, string pseudonym)
    {
        var email = $"profil-{Guid.NewGuid():N}@example.org";
        using var scope = identity.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var account = Account.CreateUser(AccountEmail.Normalize(email)!, pseudonym, 2001, PasswordHasher.Hash(Password), DateTime.UtcNow);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await db.Accounts.Where(item => item.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, AccountStatus.Active), TestContext.Current.CancellationToken);
        return email;
    }

    private static async Task<Guid> IdOfAsync(IdentityFactory identity, string email)
    {
        using var scope = identity.Services.CreateScope();
        var normalized = AccountEmail.Normalize(email);
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.AsNoTracking()
            .Where(account => account.Email == normalized)
            .Select(account => account.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> LoginTokenAsync(IdentityFactory identity, string login)
    {
        using var response = await identity.LoginAsync(login, Password);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return body.GetProperty("access_token").GetString()!;
    }
}

// The token check answers before any lookup, no database needed
public sealed class ProfileTokenTests
{
    [Fact]
    public async Task WithoutAToken_IsUnauthorized()
    {
        await using var identity = new IdentityFactory();

        using var response = await ProfileTests.GetAsync(identity, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ClientToken_IsForbidden()
    {
        await using var identity = new IdentityFactory();

        using var response = await ProfileTests.GetAsync(identity, await identity.GetTokenAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}