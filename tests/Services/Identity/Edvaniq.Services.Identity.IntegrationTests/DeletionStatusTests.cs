using System.Collections.Concurrent;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Api.Accounts;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #535: a deletion stays open until every service has confirmed it.
public sealed class DeletionStatusTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>, IAsyncLifetime
{
    private static readonly string[] Everyone = ["assessment", "content", "flashcards", "knowledge", "learningengine", "planning"];

    private readonly TestTime time = new();
    private readonly Answers answers = new();
    private IdentityFactory identity = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        // MySQL rounds to microseconds, a full second survives that.
        time.Advance(-TimeSpan.FromTicks(time.GetUtcNow().Ticks % TimeSpan.TicksPerSecond));
        identity = new IdentityFactory(
            time: time,
            connectionString: database.ConnectionString,
            configureServices: services => services.AddSingleton<IDeletionConfirmations>(answers));
        Query(db => db.DeletionOperations.ExecuteDelete());
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => identity.DisposeAsync();

    [Fact]
    public async Task Deletion_IsDoneOnlyWithTheLastConfirmation()
    {
        var (userId, _) = await DeleteAccountAsync();
        Assert.Equal(Everyone, Operation().Confirmations.Select(item => item.Service).Order(StringComparer.Ordinal));
        Assert.Equal(userId, Operation().UserId);
        answers.Confirmed = [.. Everyone[..5]];

        await RoundAsync();
        Assert.Equal((null, userId), (Operation().CompletedAt, Operation().UserId));

        answers.Confirmed = [.. Everyone];
        await RoundAsync();

        var done = Operation();
        Assert.NotNull(done.CompletedAt);
        Assert.Equal((null, DeletedUser.HashOf(userId)), (done.UserId, done.UserHash));
    }

    // After 30 days a service forgets the user, what it confirmed before still counts.
    [Fact]
    public async Task ConfirmedService_IsNotAskedAgain_EvenOnceItHasForgottenTheUser()
    {
        await DeleteAccountAsync();
        answers.Confirmed = ["planning"];
        await RoundAsync();
        var confirmedAt = Confirmation("planning").ConfirmedAt;
        Assert.NotNull(confirmedAt);

        time.Advance(TimeSpan.FromDays(31));
        answers.Confirmed = [.. Everyone.Except(["planning"])];
        answers.Asked.Clear();
        await RoundAsync();

        Assert.DoesNotContain("planning", answers.Asked);
        Assert.Equal(confirmedAt, Confirmation("planning").ConfirmedAt);
        Assert.NotNull(Operation().CompletedAt);
    }

    [Fact]
    public async Task MissingConfirmation_SendsUserDeletedAgain_AfterOneHourAndThenEverySix()
    {
        var (userId, _) = await DeleteAccountAsync();
        answers.Confirmed = [.. Everyone[..5]];

        await RoundAsync();
        await AdvanceAsync(TimeSpan.FromMinutes(59));
        Assert.Equal(1, Events(userId));
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(2, Events(userId));
        await AdvanceAsync(TimeSpan.FromHours(6) - TimeSpan.FromMinutes(1));
        Assert.Equal(2, Events(userId));
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(3, Events(userId));

        answers.Confirmed = [.. Everyone];
        await RoundAsync();
        await AdvanceAsync(TimeSpan.FromDays(1));
        Assert.Equal(3, Events(userId));
    }

    [Fact]
    public async Task Alarm_ComesAfterADay_OncePerHour_WithoutTheUser()
    {
        var (userId, name) = await DeleteAccountAsync();

        await AdvanceAsync(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, Alarms());
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await AdvanceAsync(TimeSpan.FromMinutes(59));
        Assert.Equal(1, Alarms());
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(2, Alarms());

        answers.Confirmed = [.. Everyone];
        await AdvanceAsync(TimeSpan.FromHours(1));
        await AdvanceAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, Alarms());
        Assert.DoesNotContain(
            identity.Logs.Entries.Where(entry => entry.Category == typeof(DeletionTracker).FullName),
            entry => entry.Text.Contains(userId, StringComparison.OrdinalIgnoreCase) || entry.Text.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ServiceThatFailsOrHangs_StaysOpen_AndHoldsUpNoOther()
    {
        await DeleteAccountAsync();
        answers.Confirmed = [.. Everyone];
        answers.Failing = ["planning"];
        answers.Hanging = ["content"];

        await RoundAsync();

        Assert.Equal(
            ["content", "planning"],
            Operation().Confirmations.Where(item => item.ConfirmedAt is null).Select(item => item.Service).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WithoutAnOpenDeletion_NobodyIsAsked()
    {
        await RoundAsync();

        Assert.Empty(answers.Asked);
    }

    [Fact]
    public async Task CompletedDeletion_IsGoneAfterThirtyDays()
    {
        await DeleteAccountAsync();
        answers.Confirmed = [.. Everyone];
        await RoundAsync();

        await AdvanceAsync(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        Assert.Equal(1, Query(db => db.DeletionOperations.Count()));
        await AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(0, Query(db => db.DeletionOperations.Count()));
        Assert.Equal(0, Query(db => db.Set<DeletionConfirmation>().Count()));
    }

    [Fact]
    public async Task List_ShowsEachService_AndNothingOfTheUser()
    {
        var (userId, name) = await DeleteAccountAsync();
        answers.Confirmed = ["planning"];
        await RoundAsync();

        var (exitCode, output) = await ListAsync();

        var lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(DeletionCommand.Ok, exitCode);
        Assert.Equal(7, lines.Length);
        Assert.StartsWith($"{Operation().Id:D} open, deleted ", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(", by operator", lines[0], StringComparison.Ordinal);
        Assert.Contains("  content open", lines);
        Assert.Contains(lines, line => line.StartsWith("  planning confirmed ", StringComparison.Ordinal));
        Assert.DoesNotContain(userId, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DeletedUser.HashOf(userId), output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(name, output, StringComparison.OrdinalIgnoreCase);
    }

    // #538: a request by mail goes the same way and leaves a trace without the user
    [Fact]
    public async Task OperatorsCommand_ForAUserAccount_IsFollowedAndNamedInTheList()
    {
        var email = $"request-{Guid.NewGuid():N}@example.org";
        var user = Account.CreateUser(email, "Lernfuchs", 2000, "hash", time.GetUtcNow().UtcDateTime);
        Query(db =>
        {
            db.Accounts.Add(user);
            return db.SaveChanges();
        });

        Assert.Equal(
            AccountCommand.Ok,
            await AccountCommand.RunAsync(identity.Services, ["account", "delete", email], TextReader.Null, TextWriter.Null, TextWriter.Null));
        Assert.Equal((DeletionTrigger.Operator, user.Id.ToString("D")), (Operation().Trigger, Operation().UserId));
        answers.Confirmed = [.. Everyone];
        await RoundAsync();

        var (_, output) = await ListAsync();
        Assert.Matches($"^{Operation().Id:D} done .*, by operator\r?\n", output);
        Assert.Null(Operation().UserId);
        Assert.All([email, "Lernfuchs", $"{user.Id}"], text => Assert.DoesNotContain(text, output, StringComparison.OrdinalIgnoreCase));
        Assert.All(
            identity.Logs.Entries,
            entry => Assert.DoesNotContain(email, entry.Text, StringComparison.OrdinalIgnoreCase));
    }

    // Deletions from before the trigger was kept
    [Fact]
    public async Task List_WithoutATrigger_LeavesItOut()
    {
        await DeleteAccountAsync();
        Query(db => db.DeletionOperations.ExecuteUpdate(set => set.SetProperty(operation => operation.Trigger, (DeletionTrigger?)null)));

        var (_, output) = await ListAsync();

        Assert.EndsWith(", repeats 0", output.Split(Environment.NewLine)[0], StringComparison.Ordinal);
    }

    // Only the operator on the server deletes someone else's account
    [Fact]
    public void OnlyTheOwnAccount_HasAnEndpoint()
    {
        using var client = identity.CreateClient();

        var routes = identity.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("delet", StringComparison.OrdinalIgnoreCase)
                || endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("DELETE") == true)
            .Select(endpoint => endpoint.RoutePattern.RawText);

        Assert.Equal(["/accounts/deletion"], routes);
    }

    [Fact]
    public async Task List_WithoutDeletions_SaysSo_AndAnythingElseIsInvalid()
    {
        Assert.Equal((DeletionCommand.Ok, "no deletions"), await ListAsync());

        using var error = new StringWriter();
        Assert.Equal(DeletionCommand.Invalid, await DeletionCommand.RunAsync(identity.Services, ["deletions", "drop"], TextWriter.Null, error));
        Assert.Equal("Usage: deletions list.", error.ToString().Trim());
    }

    // The way of the operator's command, an own deletion takes the same step.
    private async Task<(string UserId, string Name)> DeleteAccountAsync()
    {
        var name = $"team{Guid.NewGuid():N}"[..20];
        var (_, output, _) = await identity.SetAccountAsync(name, "a long enough password");
        using var scope = identity.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AccountDeletion>().DeleteAsync(name, Cancel));
        return (output.Trim().Split(' ')[^1], name);
    }

    private Task RoundAsync() => identity.Services.GetRequiredService<DeletionTracker>().RunOnceAsync(Cancel);

    private Task AdvanceAsync(TimeSpan by)
    {
        time.Advance(by);
        return RoundAsync();
    }

    private async Task<(int ExitCode, string Output)> ListAsync()
    {
        using var output = new StringWriter();
        var exitCode = await DeletionCommand.RunAsync(identity.Services, ["deletions", "list"], output, TextWriter.Null);
        return (exitCode, output.ToString().TrimEnd());
    }

    private DeletionOperation Operation() =>
        Query(db => db.DeletionOperations.Include(operation => operation.Confirmations).AsNoTracking().Single());

    private DeletionConfirmation Confirmation(string service) => Operation().Confirmations.Single(item => item.Service == service);

    private int Alarms() =>
        identity.Logs.Entries.Count(entry => entry.Message == "Account deletions not confirmed within 24 hours: 1");

    private int Events(string userId)
    {
        var subject = EventRoute.For(typeof(UserDeleted)).Subject;
        return Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Count(payload => JsonSerializer.Deserialize<UserDeleted>(payload, JsonSerializerOptions.Web)!.UserId == userId);
    }

    private T Query<T>(Func<IdentityDbContext, T> query)
    {
        using var scope = identity.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    private sealed class Answers : IDeletionConfirmations
    {
        public HashSet<string> Confirmed { get; set; } = [];

        public HashSet<string> Failing { get; set; } = [];

        public HashSet<string> Hanging { get; set; } = [];

        public ConcurrentBag<string> Asked { get; } = [];

        public async Task<bool> IsConfirmedAsync(string service, string userHash, CancellationToken cancellationToken)
        {
            Asked.Add(service);
            if (Hanging.Contains(service))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Failing.Contains(service) ? throw new HttpRequestException("down") : Confirmed.Contains(service);
        }
    }
}