using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.EventFlowTests;

// #429: the script that decides over a rollback after a deploy, run here before it gets there.
[Collection(FlowCollection.Name)]
public sealed class SmokeTestScriptTests(FlowServices services, BrowserServices browsers) : IClassFixture<BrowserServices>, IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(4);

    private readonly FlowSteps steps = new(services);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        services.DueCardsAreDown = null;
        browsers.FlashcardsIsDown = null;
        steps.Dispose();
    }

    [Fact]
    public async Task Walkthrough_Passes_AndTheAccountLeavesNoTrace()
    {
        await NeedsShellAsync();
        var bob = $"bob-{Guid.NewGuid():N}";
        var ofBob = await LearnAsync(bob);
        await browsers.CreateInviteCodeAsync(Cancel);
        var redeemed = RedeemedInvites();
        var (paid, simulated, spent) = await CostsAsync();
        var (account, password) = NewAccount();
        var user = await browsers.CreateTestDoubleAsync(account, password, Cancel);
        ProviderIsDown(new DateTime(2026, 12, 24, 18, 30, 0, DateTimeKind.Utc));

        // two calls per plan, right after a deploy it has no number of due cards at first
        const int Refused = 6;
        var dueCalls = 0;
        var flashcardsCalls = 0;
        browsers.FlashcardsIsDown = () => Interlocked.Increment(ref flashcardsCalls) <= 2;
        services.DueCardsAreDown = () => HasMistakeCard(user) && Interlocked.Increment(ref dueCalls) <= Refused;

        var (exitCode, output) = await RunAsync(account, password, async stop =>
        {
            var document = await PastedAsync(user, stop);
            Assert.True(services.QueryContent(db => db.Documents.IgnoreQueryFilters().Single(entry => entry.Id == document).UsesTestDouble));
            await steps.AnalyzeAsync(document, stop);
        });

        TestContext.Current.TestOutputHelper?.WriteLine(output);
        Assert.True(exitCode == 0, output);
        Assert.Contains("Walkthrough step 18/18: reviewed", output, StringComparison.Ordinal);
        Assert.Contains("Walkthrough passed", output, StringComparison.Ordinal);
        var took = Regex.Match(output, @"Walkthrough took (\d+) s");
        Assert.True(took.Success && int.Parse(took.Groups[1].Value, CultureInfo.InvariantCulture) <= 120, $"Too close to the limit of the script. {output}");
        Assert.True(dueCalls > Refused, $"The walkthrough gave up on the due cards after {dueCalls} calls.");

        // #618: an outage of the real provider is told, the deploy stays
        Assert.Contains("::warning::KI-Anbieter nicht erreichbar seit 2026-12-24 18:30 UTC", output, StringComparison.Ordinal);
        Assert.Contains("Summary: KI-Anbieter nicht erreichbar seit 2026-12-24 18:30 UTC", output, StringComparison.Ordinal);
        Assert.DoesNotContain(password, output, StringComparison.Ordinal);
        var left = OwnedData.Of(services, user);
        Assert.All(left, service => Assert.NotEmpty(service.Value));
        Assert.All(["Card: ", "Answer: "], table => Assert.Contains(left["flashcards"], row => row.StartsWith(table, StringComparison.Ordinal)));

        await browsers.DeleteAccountAsync(account, Cancel);

        await FlowSteps.WaitForAsync(
            () => Task.FromResult(OwnedData.Of(services, user).Values.All(rows => rows.Count == 0)), "A service kept data of the smoke account.");
        Assert.Equal(ofBob, OwnedData.Of(services, bob));

        // #616: nothing in the paid costs, the budget or the invitations, and no account left
        var after = await CostsAsync();
        Assert.Equal((paid, spent), (after.Paid, after.Spent));
        Assert.True(after.Simulated > simulated, "The simulated calls of the walkthrough are missing in their own sums.");
        Assert.Equal(redeemed, RedeemedInvites());
        Assert.False(browsers.QueryIdentity(db => db.Accounts.Any(entry => entry.Name == account)));
    }

    // Identity holds the account itself, every other service with a database may hold data of its user.
    [Fact]
    public void OwnedData_CoversEveryServiceWithADatabase()
    {
        var compose = File.ReadAllText(Path.Combine(Root(), "deploy", "compose.yml"));
        var deployed = Regex.Matches(compose, "^  ([a-z]+)-migrate:", RegexOptions.Multiline).Select(match => match.Groups[1].Value);

        Assert.Equal(deployed.Except(["identity"]).Order(), OwnedData.Of(services, "nobody").Keys.Order());
    }

    [Fact]
    public async Task BrokenStep_FailsTheScript_AndIsNamed()
    {
        await NeedsShellAsync();
        var (account, password) = NewAccount();

        var (exitCode, output) = await RunAsync(account, password, _ => Task.CompletedTask);

        Assert.True(exitCode != 0, output);
        Assert.Contains("::error::Walkthrough failed at step 1/18 (login)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Walkthrough passed", output, StringComparison.Ordinal);
    }

    private static (string Name, string Password) NewAccount() =>
        ($"smoke-{RandomNumberGenerator.GetHexString(10, lowercase: true)}", RandomNumberGenerator.GetHexString(48, lowercase: true));

    // Somebody else with data in every service, read once nothing is on its way any more.
    private async Task<Dictionary<string, List<string>>> LearnAsync(string user)
    {
        var token = TestTokens.Create(user);
        var topics = await steps.TopicsWithQuestionsAsync(token, user);
        await steps.AnswerRightAsync(token, topics[0], Cancel);
        await FlowSteps.WaitForAsync(
            () => Task.FromResult(services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Any(record => record.OwnerId == user))),
            "LearningEngine never got the answer.");
        AddCard(user);
        AddPaidCall(user);
        var data = OwnedData.Of(services, user);
        await FlowSteps.WaitForAsync(
            async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
                var before = data;
                data = OwnedData.Of(services, user);
                return before.All(service => service.Value.SequenceEqual(data[service.Key]));
            },
            "The data of the other user kept changing.");
        Assert.All(data, service => Assert.NotEmpty(service.Value));
        Assert.All(["PageCharge: ", "GenerationCharge: "], quota => Assert.Contains(data["content"], row => row.StartsWith(quota, StringComparison.Ordinal)));
        return data;
    }

    private void ProviderIsDown(DateTime since) =>
        services.QueryContent(db =>
        {
            db.AiProviderChecks.ExecuteDelete();
            var check = AiProviderCheck.Start(since);
            check.Record(AiProviderHealth.Unreachable, since);
            check.Record(AiProviderHealth.Unreachable, DateTime.UtcNow);
            db.AiProviderChecks.Add(check);
            return db.SaveChanges();
        });

    private void AddPaidCall(string user) =>
        services.QueryContent(db =>
        {
            db.AiAttempts.Add(AiAttempt.Of(
                Guid.NewGuid(), 1, user, Guid.NewGuid(), AiAttempt.Topics, "vendor/model-1", "topics-1", DateTime.UtcNow, TimeSpan.FromSeconds(1),
                10, 3, 0.25m, AiAttemptOutcome.Answered, default));
            return db.SaveChanges();
        });

    // Yesterday to tomorrow, midnight may pass on the way
    private async Task<(AiUsageTotal Paid, int Simulated, decimal Spent)> CostsAsync()
    {
        using var scope = services.Content.Services.CreateScope();
        var report = scope.ServiceProvider.GetRequiredService<AiUsageReport>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var paid = await report.PerDayAsync(today.AddDays(-1), today.AddDays(1), Cancel);
        var simulated = await report.PerDayAsync(today.AddDays(-1), today.AddDays(1), Cancel, simulated: true);
        var budget = await scope.ServiceProvider.GetRequiredService<IAiBudget>().StateAsync(Cancel);
        return (paid.Values.Aggregate(AiUsageTotal.Plus), simulated.Values.Sum(day => day.Calls), budget.Spent);
    }

    private int RedeemedInvites() => browsers.QueryIdentity(db => db.InviteCodes.Count(invite => invite.RedeemedAt != null));

    private bool HasMistakeCard(string user) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().Any(card => card.OwnerId == user && card.Origin == CardOrigin.Mistake));

    // the generated ones may still be on their way
    private void AddCard(string user) =>
        services.QueryFlashcards(db =>
        {
            db.Cards.Add(Card.Create(Guid.NewGuid(), user, Guid.NewGuid(), "Was spaltet Licht?", "Wasser", DateTime.UtcNow));
            return db.SaveChanges();
        });

    private async Task<Guid> PastedAsync(string user, CancellationToken stop)
    {
        while (true)
        {
            var pasted = services.QueryContent(db => db.Documents.IgnoreQueryFilters()
                .Where(document => document.OwnerId == user).Select(document => document.Id).ToList());
            if (pasted.Count > 0)
            {
                return Assert.Single(pasted);
            }

            await Task.Delay(200, stop);
        }
    }

    // Worker does what the content worker would do meanwhile, it stops with the script.
    private async Task<(int ExitCode, string Output)> RunAsync(string account, string password, Func<CancellationToken, Task> worker)
    {
        using var certificate = NewCertificate();
        var trusted = Path.Combine(Path.GetTempPath(), $"edvaniq-smoke-{Guid.NewGuid():N}.pem");
        await File.WriteAllTextAsync(trusted, certificate.ExportCertificatePem(), Cancel);
        var summary = Path.ChangeExtension(trusted, ".md");
        await File.WriteAllTextAsync(summary, "", Cancel);
        try
        {
            var start = Bash(Path.Combine(Root(), "deploy", "smoke-test.sh"));
            start.Environment["SMOKE_BASE_URL"] = browsers.ListenOnHttps(certificate);
            start.Environment["SMOKE_TRIES"] = "1";
            start.Environment["SMOKE_ACCOUNT"] = account;
            start.Environment["SMOKE_PASSWORD"] = password;
            start.Environment["GITHUB_STEP_SUMMARY"] = summary;

            // curl and Python still check the certificate, they only trust this one
            start.Environment["CURL_CA_BUNDLE"] = trusted;
            start.Environment["SSL_CERT_FILE"] = trusted;
            using var process = Process.Start(start)!;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            stop.CancelAfter(Limit);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(stop.Token);
                var error = process.StandardError.ReadToEndAsync(stop.Token);
                var working = worker(stop.Token);
                var exit = process.WaitForExitAsync(stop.Token);
                if (await Task.WhenAny(working, exit) == working)
                {
                    await working;
                }

                await exit;
                var text = $"{await output}{await error}Summary: {await File.ReadAllTextAsync(summary, stop.Token)}";
                await stop.CancelAsync();
                try
                {
                    await working;
                }
                catch (OperationCanceledException)
                {
                    // the script ended first, its output tells why
                }

                return (process.ExitCode, text);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            File.Delete(trusted);
            File.Delete(summary);
        }
    }

    // Only a developer's machine may go without, the CI has to run the script.
    internal static async Task NeedsShellAsync()
    {
        if (OperatingSystem.IsWindows() && !File.Exists(GitBash))
        {
            Assert.Skip("no bash on this machine");
        }

        using var process = Process.Start(Bash("-c", "curl --version && python3 --version"))!;
        await process.StandardOutput.ReadToEndAsync(Cancel);
        await process.WaitForExitAsync(Cancel);
        if (process.ExitCode != 0)
        {
            Assert.False(Environment.GetEnvironmentVariable("CI") == "true", "The CI has no curl or python3 for the smoke test.");
            Assert.Skip("no curl or python3 on this machine");
        }
    }

    private const string GitBash = @"C:\Program Files\Git\bin\bash.exe";

    // The one in System32 would start WSL.
    internal static ProcessStartInfo Bash(params string[] arguments) =>
        new(OperatingSystem.IsWindows() ? GitBash : "bash", arguments) { RedirectStandardOutput = true, RedirectStandardError = true };

    private static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=edvaniq smoke test", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var signed = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        // Windows can't serve TLS with a key that lives only in memory
        return X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    internal static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Edvaniq.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Edvaniq.slnx not found above " + AppContext.BaseDirectory);
        }

        return directory.FullName;
    }
}