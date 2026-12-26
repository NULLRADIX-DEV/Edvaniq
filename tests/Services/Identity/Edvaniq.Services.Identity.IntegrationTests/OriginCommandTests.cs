using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Identity.Api.Exports;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #1420: the operator signs an export with a key of its own.
public class OriginCommandTests
{
    private static readonly byte[] Origin = new ExportOrigin(
        ExportOrigin.CurrentVersion, ExportOrigin.SystemName, "content", new DateTime(2026, 12, 27, 10, 15, 0, DateTimeKind.Utc),
        [new ExportedFile("content.json", new string('a', 64))], ["topicSummary.text"]).ToJson();

    [Fact]
    public async Task Sign_CarriesTheOrigin_AndHoldsAgainstThePublicKey()
    {
        await using var identity = Identity(IdentityFactory.NewSigningKey());
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var (exitCode, signed, error) = await RunAsync(identity, "sign", Origin);
        var (_, printed, _) = await RunAsync(identity, "key", []);

        Assert.Equal((OriginCommand.Ok, ""), (exitCode, error));
        var parts = signed.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Equal(Origin, Base64UrlEncoder.DecodeBytes(parts[1]));
        var publicKey = JsonDocument.Parse(printed).RootElement;
        var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0])).RootElement;
        Assert.Equal("ES256", header.GetProperty("alg").GetString());
        Assert.Equal("edvaniq-export+jws", header.GetProperty("typ").GetString());
        Assert.Equal(publicKey.GetProperty("kid").GetString(), header.GetProperty("kid").GetString());
        Assert.InRange(header.GetProperty("iat").GetInt64(), before, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.True(Holds(publicKey, signed));
        Assert.False(Holds(publicKey, $"{parts[0]}.{Base64UrlEncoder.Encode([.. Origin, (byte)' '])}.{parts[2]}"));
    }

    [Fact]
    public async Task Key_PrintsOnlyThePublicHalf_AndIsNotTheOneOfTheTokens()
    {
        var key = IdentityFactory.NewSigningKey();
        await using var identity = Identity(key);

        var (exitCode, printed, _) = await RunAsync(identity, "key", []);

        Assert.Equal(OriginCommand.Ok, exitCode);
        Assert.Equal(["kty", "crv", "x", "y", "kid", "use", "alg"], JsonDocument.Parse(printed).RootElement.EnumerateObject().Select(property => property.Name));
        var published = await identity.CreateClient().GetStringAsync("/.well-known/jwks", TestContext.Current.CancellationToken);
        Assert.DoesNotContain(JsonDocument.Parse(printed).RootElement.GetProperty("kid").GetString()!, published, StringComparison.Ordinal);
        Assert.Empty(identity.Logs.Containing(key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"sub\":\"alice\"}")]
    [InlineData("any text")]
    public async Task Sign_RefusesAnythingButAnOrigin(string input)
    {
        await using var identity = Identity(IdentityFactory.NewSigningKey());

        var (exitCode, signed, error) = await RunAsync(identity, "sign", Encoding.UTF8.GetBytes(input));

        Assert.Equal((OriginCommand.Invalid, ""), (exitCode, signed));
        Assert.Contains("nothing signed", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sign_RefusesTooMuchInput()
    {
        await using var identity = Identity(IdentityFactory.NewSigningKey());

        Assert.Equal(OriginCommand.Invalid, (await RunAsync(identity, "sign", new byte[OriginCommand.MaxBytes + 1])).ExitCode);
    }

    // Identity itself runs without the key.
    [Theory]
    [InlineData(null)]
    [InlineData("no key")]
    public async Task WithoutAKey_OnlyTheCommandFails(string? key)
    {
        await using var identity = Identity(key);

        var (exitCode, signed, error) = await RunAsync(identity, "sign", Origin);
        using var token = await identity.RequestTokenAsync();

        Assert.Equal((OriginCommand.Failed, ""), (exitCode, signed));
        Assert.Equal("Exports:SigningKey must be a P-256 private key, PKCS#8 in Base64.", error);
        Assert.True(token.IsSuccessStatusCode);
    }

    [Fact]
    public async Task UnknownArguments_ShowTheUsage()
    {
        await using var identity = Identity(IdentityFactory.NewSigningKey());

        Assert.Equal(OriginCommand.Invalid, (await RunAsync(identity, "verify", Origin)).ExitCode);
    }

    private static IdentityFactory Identity(string? key) => new(new Dictionary<string, string?> { [OriginCommand.KeySetting] = key });

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(IdentityFactory identity, string action, byte[] input)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var stream = new MemoryStream(input);
        var exitCode = await OriginCommand.RunAsync(identity.Services, ["origin", action], stream, output, error);
        return (exitCode, output.ToString().Trim(), error.ToString().Trim());
    }

    private static bool Holds(JsonElement publicKey, string signed)
    {
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64UrlEncoder.DecodeBytes(publicKey.GetProperty("x").GetString()),
                Y = Base64UrlEncoder.DecodeBytes(publicKey.GetProperty("y").GetString()),
            },
        });
        var end = signed.LastIndexOf('.');
        return key.VerifyData(Encoding.ASCII.GetBytes(signed[..end]), Base64UrlEncoder.DecodeBytes(signed[(end + 1)..]), HashAlgorithmName.SHA256);
    }
}