using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Gives the same name for every account, or none. Counts the calls.
internal sealed class FakeAccountProfile(string? name = null) : IAccountProfile
{
    public List<string> Asked { get; } = [];

    public Task<string?> NameAsync(string account, CancellationToken cancellationToken = default)
    {
        Asked.Add(account);
        return Task.FromResult(name);
    }

    public int Forgotten { get; private set; }

    public void Forget() => Forgotten++;
}