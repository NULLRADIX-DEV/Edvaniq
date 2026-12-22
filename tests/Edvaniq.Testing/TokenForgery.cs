using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

using Microsoft.IdentityModel.Tokens;

namespace Edvaniq.Testing;

// #265: what an attacker makes of a real token, for tests that every check turns it away.
public static class TokenForgery
{
    // Same claims, no signature at all.
    public static string Unsigned(string token) =>
        $"{Encode(new JsonObject { ["alg"] = "none", ["typ"] = "JWT" })}.{token.Split('.')[1]}.";

    // One claim changed, the original header and signature kept.
    public static string WithClaim(string token, string name, string value)
    {
        var parts = token.Split('.');
        var payload = JsonNode.Parse(Base64UrlEncoder.Decode(parts[1]))!.AsObject();
        payload[name] = value;
        return $"{parts[0]}.{Encode(payload)}.{parts[2]}";
    }

    // Same claims, signed with HMAC and the public key as its secret, the old algorithm confusion.
    public static string SignedWithPublicKey(string token, byte[] publicKey, string? keyId)
    {
        var header = new JsonObject { ["alg"] = "HS256", ["typ"] = "JWT" };
        if (keyId is not null)
        {
            header["kid"] = keyId;
        }

        var unsigned = $"{Encode(header)}.{token.Split('.')[1]}";
        var signature = HMACSHA256.HashData(publicKey, Encoding.ASCII.GetBytes(unsigned));
        return $"{unsigned}.{Base64UrlEncoder.Encode(signature)}";
    }

    private static string Encode(JsonNode json) => Base64UrlEncoder.Encode(json.ToJsonString());
}