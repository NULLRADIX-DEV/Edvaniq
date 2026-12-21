using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

internal sealed class FakePasswordReset : IPasswordReset
{
    public ResendOutcome Requested { get; set; } = new(ResendResult.Sent);

    public Queue<ResetOutcome> Answers { get; } = new();

    public List<string> Addresses { get; } = [];

    public List<(string Token, string Password)> Completed { get; } = [];

    public Task<ResendOutcome> RequestAsync(string email, CancellationToken cancellationToken = default)
    {
        Addresses.Add(email);
        return Task.FromResult(Requested);
    }

    public Task<ResetOutcome> CompleteAsync(string token, string password, CancellationToken cancellationToken = default)
    {
        Completed.Add((token, password));
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : new ResetOutcome(ResetResult.Done));
    }
}