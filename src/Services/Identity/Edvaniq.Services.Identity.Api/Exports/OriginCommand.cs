using System.Security.Cryptography;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Identity.Api.Tokens;

using Microsoft.IdentityModel.Tokens;

namespace Edvaniq.Services.Identity.Api.Exports;

// origin sign and origin key, see docs/tokens.md#exporte-signieren
internal static class OriginCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;

    // Never the key of the tokens, a signed export must not pass as one.
    public const string KeySetting = "Exports:SigningKey";
    public const string Type = "edvaniq-export+jws";
    public const int MaxBytes = 4 * 1024 * 1024;

    public static bool Matches(string[] args) => args is ["origin", ..];

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, Stream input, TextWriter output, TextWriter error)
    {
        if (args is not ["origin", "sign" or "key"])
        {
            await error.WriteLineAsync($"Usage: origin sign, with {ExportOrigin.FileName} on standard input, or origin key.");
            return Invalid;
        }

        if (!SigningKey.TryLoad(services.GetRequiredService<IConfiguration>()[KeySetting] ?? "", out var key))
        {
            await error.WriteLineAsync($"{KeySetting} must be a P-256 private key, PKCS#8 in Base64.");
            return Failed;
        }

        using (key)
        {
            var publicKey = SigningKey.PublicKeyOf(key);
            if (args[1] == "key")
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(publicKey, JsonSerializerOptions.Web));
                return Ok;
            }

            var origin = await ReadAsync(input);
            if (origin is null || ExportOrigin.Read(origin) is null)
            {
                await error.WriteLineAsync($"This is no {ExportOrigin.FileName} of an export, nothing signed.");
                return Invalid;
            }

            await output.WriteLineAsync(Sign(key, publicKey.Kid, origin, services.GetRequiredService<TimeProvider>().GetUtcNow()));
            return Ok;
        }
    }

    // A compact JWS, iat is when it was signed.
    private static string Sign(ECDsa key, string keyId, byte[] origin, DateTimeOffset now)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(new { alg = SecurityAlgorithms.EcdsaSha256, typ = Type, kid = keyId, iat = now.ToUnixTimeSeconds() });
        var content = $"{Base64UrlEncoder.Encode(header)}.{Base64UrlEncoder.Encode(origin)}";
        var signature = key.SignData(System.Text.Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{content}.{Base64UrlEncoder.Encode(signature)}";
    }

    private static async Task<byte[]?> ReadAsync(Stream input)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            if (copy.Length + read > MaxBytes)
            {
                return null;
            }

            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }
}