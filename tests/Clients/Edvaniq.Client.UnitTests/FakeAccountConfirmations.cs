using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

internal sealed class FakeAccountConfirmations(ResendOutcome? outcome = null, ConfirmOutcome? confirmed = null) : IAccountConfirmations
{
    public List<string> Resent { get; } = [];

    public List<string> Tokens { get; } = [];

    public Task<ResendOutcome> ResendAsync(string email, CancellationToken cancellationToken = default)
    {
        Resent.Add(email);
        return Task.FromResult(outcome ?? new ResendOutcome(ResendResult.Sent));
    }

    public Task<ConfirmOutcome> ConfirmAsync(string token, CancellationToken cancellationToken = default)
    {
        Tokens.Add(token);
        return Task.FromResult(confirmed ?? new ConfirmOutcome(ConfirmResult.Confirmed));
    }
}