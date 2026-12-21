using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

internal sealed class FakeRegistration : IRegistration
{
    public Queue<CallOutcome<LegalVersions>> Versions { get; } = new();

    public Queue<CallOutcome<MailSent>> Answers { get; } = new();

    public List<(NewAccount Account, LegalVersions Accepted)> Registered { get; } = [];

    public int VersionCalls { get; private set; }

    public Task<CallOutcome<LegalVersions>> LegalVersionsAsync(CancellationToken cancellationToken = default)
    {
        VersionCalls++;
        return Task.FromResult(Versions.Count > 0 ? Versions.Dequeue() : CallOutcome<LegalVersions>.Ok(new LegalVersions("t1", "p1")));
    }

    public Task<CallOutcome<MailSent>> RegisterAsync(NewAccount account, LegalVersions accepted, CancellationToken cancellationToken = default)
    {
        Registered.Add((account, accepted));
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : CallOutcome<MailSent>.Ok(new MailSent()));
    }
}