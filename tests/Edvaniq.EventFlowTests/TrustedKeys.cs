using Edvaniq.Testing;

using Microsoft.IdentityModel.Tokens;

namespace Edvaniq.EventFlowTests;

// Identity's key only counts while BrowserServices runs, every other test class stays on TestTokens.
public sealed class TrustedKeys
{
    private volatile SecurityKey? identity;

    public IEnumerable<SecurityKey> Current => identity is { } key ? [TestTokens.SigningKey, key] : [TestTokens.SigningKey];

    public void Trust(SecurityKey key) => identity = key;

    public void TrustOnlyTests() => identity = null;
}