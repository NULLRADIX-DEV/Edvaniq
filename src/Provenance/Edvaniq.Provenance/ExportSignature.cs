using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Provenance;

// The signature of an export, a compact JWS with herkunft.json as its content.
public sealed record ExportSignature(string KeyId, DateTimeOffset SignedAt, byte[] Origin, string SignedText, byte[] Value)
{
    public const string FileName = "herkunft.jws";
    public const string Algorithm = "ES256";
    public const string Type = "edvaniq-export+jws";

    // An unknown field makes the header invalid, a key in it above all.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    // What gets signed, as ASCII.
    public static string TextToSign(string keyId, DateTimeOffset now, byte[] origin) =>
        $"{Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Header(Algorithm, Type, keyId, now.ToUnixTimeSeconds()), Options))}.{Base64Url.EncodeToString(origin)}";

    public static string Join(string signedText, byte[] value) => $"{signedText}.{Base64Url.EncodeToString(value)}";

    // Null unless it has exactly our form. Says nothing yet about whether the signature is right.
    public static ExportSignature? Read(string text)
    {
        var parts = text.Trim().Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var header = JsonSerializer.Deserialize<Header>(Base64Url.DecodeFromChars(parts[0]), Options);
            return header is { Alg: Algorithm, Typ: Type }
                ? new(header.Kid, DateTimeOffset.FromUnixTimeSeconds(header.Iat), Base64Url.DecodeFromChars(parts[1]), $"{parts[0]}.{parts[1]}", Base64Url.DecodeFromChars(parts[2]))
                : null;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record Header(string Alg, string Typ, string Kid, long Iat);
}

// The public half of a P-256 key, X and Y as in a JWK.
public sealed record ExportKey(string Id, string X, string Y);