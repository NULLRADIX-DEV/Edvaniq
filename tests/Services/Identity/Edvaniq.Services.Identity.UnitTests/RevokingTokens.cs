using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.UnitTests;

internal sealed class RevokingTokens : IAccountTokens
{
    public List<(Guid, TokenPurpose)> Revoked { get; } = [];

    public void Add(AccountToken token) => throw new NotSupportedException();

    public Task<AccountToken?> FindByHashAsync(string hash, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid?> TryUseAsync(string hash, TokenPurpose purpose, DateTime now, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<AccountToken>> SinceAsync(Guid accountId, TokenPurpose purpose, DateTime since, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task RevokeAsync(Guid accountId, TokenPurpose purpose, DateTime now, CancellationToken cancellationToken)
    {
        Revoked.Add((accountId, purpose));
        return Task.CompletedTask;
    }
}