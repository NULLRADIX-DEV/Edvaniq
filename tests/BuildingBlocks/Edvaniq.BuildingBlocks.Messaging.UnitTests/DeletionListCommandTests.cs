using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.BuildingBlocks.Messaging.UnitTests;

public sealed class DeletionListCommandTests
{
    private const string End = """{"kind":"end","count":1}""";
    private static readonly string First = Line("0197a000-0000-7000-8000-000000000001", "2026-12-01T08:00:00Z");

    private readonly FakeReplay replay = new();

    [Fact]
    public async Task Repeat_TakesTheListsOfSeveralServices_AsOne()
    {
        var later = Line("0197a000-0000-7000-8000-000000000001", "2026-12-01T09:00:00Z", ",\"choice\":true");

        var (exitCode, output, _) = await RunAsync($"{later}\n{End}\n{First}\n{End}\n{{\"kind\":\"end\",\"count\":0}}\n", "repeat");

        Assert.Equal(DeletionListCommand.Ok, exitCode);
        var entry = Assert.Single(replay.Repeated!);
        Assert.Equal(new DeletionEntry("0197a000-0000-7000-8000-000000000001", new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), true), entry);
        Assert.Equal("thing: 1 listed, 1 deleted, 3 without a choice", output.Trim());
    }

    [Fact]
    public async Task Repeat_KeepsWhatTheUserWantedGone_WhenTheListsDisagree()
    {
        var yes = First.Replace("}", ",\"choice\":true}");
        var no = First.Replace("}", ",\"choice\":false}");

        await RunAsync($"{yes}\n{End}\n{no}\n{End}\n", "repeat");

        Assert.True(Assert.Single(replay.Repeated!).Choice);
    }

    [Fact]
    public async Task DryRun_ReachesTheService()
    {
        var (_, output, _) = await RunAsync($"{First}\n{End}\n", "repeat", "--dry-run");

        Assert.True(replay.DryRun);
        Assert.StartsWith("thing: 1 listed, 1 to delete", output);
    }

    // One bad line anywhere and nothing is deleted at all.
    [Theory]
    [InlineData("not json", 2)]
    [InlineData("", 2)]
    [InlineData("null", 2)]
    [InlineData("""{"kind":"unknown","key":"0197a000-0000-7000-8000-000000000002","deletedAt":"2026-12-01T08:00:00Z"}""", 2)]
    [InlineData("""{"kind":"thing","key":"alice@example.org","deletedAt":"2026-12-01T08:00:00Z"}""", 2)]
    [InlineData("""{"kind":"thing","deletedAt":"2026-12-01T08:00:00Z"}""", 2)]
    [InlineData("""{"kind":"thing","key":"0197a000-0000-7000-8000-000000000002"}""", 2)]
    [InlineData("""{"kind":"thing","key":"0197a000-0000-7000-8000-000000000002","deletedAt":"2026-12-01T08:00:00"}""", 2)]
    [InlineData("""{"kind":"thing","key":"0197a000-0000-7000-8000-000000000002","deletedAt":"2027-12-01T08:00:00Z"}""", 2)]
    [InlineData("""{"kind":"thing","key":"0197a000-0000-7000-8000-000000000002","deletedAt":"2026-12-01T08:00:00Z","name":"Alice"}""", 2)]
    [InlineData("""{"kind":"end","count":7}""", 2)]
    public async Task BrokenLine_StopsBeforeAnythingIsDeleted(string line, int number)
    {
        var (exitCode, output, error) = await RunAsync($"{First}\n{line}\n{End}\n", "repeat");

        Assert.Equal(DeletionListCommand.Invalid, exitCode);
        Assert.Null(replay.Repeated);
        Assert.Empty(output);
        Assert.StartsWith($"Line {number} is wrong", error);
        Assert.DoesNotContain("alice", error, StringComparison.OrdinalIgnoreCase);
    }

    // A failed export or a broken pipe must not look like a short list.
    [Theory]
    [InlineData("")]
    [InlineData("cut")]
    public async Task ListWithoutItsEnd_IsRefused(string kind)
    {
        var (exitCode, _, _) = await RunAsync(kind.Length == 0 ? "" : $"{First}\n", "repeat");

        Assert.Equal(DeletionListCommand.Invalid, exitCode);
        Assert.Null(replay.Repeated);
    }

    // The merged list goes to every service, a kind of others is no mistake.
    [Fact]
    public async Task KindOfAnotherService_IsPassedOver()
    {
        var (exitCode, output, _) = await RunAsync(
            $"{First.Replace("thing", "elsewhere")}\n{End}\n", "repeat");

        Assert.Equal(DeletionListCommand.Ok, exitCode);
        Assert.Empty(replay.Repeated!);
        Assert.StartsWith("thing: 0 listed", output);
    }

    [Fact]
    public async Task Export_CanBeRepeatedAsItIs()
    {
        replay.Remembered = [new DeletionEntry("0197a000-0000-7000-8000-000000000003", new(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), false)];

        var (exported, list, _) = await RunAsync("", "export");
        var (repeated, _, _) = await RunAsync(list, "repeat");

        Assert.Equal((DeletionListCommand.Ok, DeletionListCommand.Ok), (exported, repeated));
        Assert.Equal(replay.Remembered, replay.Repeated);
    }

    [Theory]
    [InlineData]
    [InlineData("drop")]
    [InlineData("repeat", "--force")]
    [InlineData("export", "--dry-run")]
    public async Task OtherArguments_ShowTheUsage(params string[] command)
    {
        var (exitCode, _, error) = await RunAsync("", command);

        Assert.Equal(DeletionListCommand.Invalid, exitCode);
        Assert.StartsWith("Usage:", error);
    }

    private static string Line(string key, string deletedAt, string more = "") =>
        $"{{\"kind\":\"thing\",\"key\":\"{key}\",\"deletedAt\":\"{deletedAt}\"{more}}}";

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(string input, params string[] command)
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(new Today())
            .AddSingleton(new DeletionKind("thing", Repeated: true))
            .AddSingleton(new DeletionKind("elsewhere", Repeated: false))
            .AddKeyedSingleton<IDeletionReplay>("thing", replay)
            .BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await DeletionListCommand.RunAsync(services, ["deletions", .. command], new StringReader(input), output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private sealed class Today : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeReplay : IDeletionReplay
    {
        public IReadOnlyList<DeletionEntry> Remembered { get; set; } = [];

        public IReadOnlyList<DeletionEntry>? Repeated { get; private set; }

        public bool DryRun { get; private set; }

        public IReadOnlyList<DeletionEntry> Export() => Remembered;

        public bool IsKey(string key) => Guid.TryParse(key, out _);

        public Task<DeletionCounts> RepeatAsync(IReadOnlyList<DeletionEntry> entries, bool dryRun, CancellationToken cancellationToken)
        {
            (Repeated, DryRun) = (entries, dryRun);
            return Task.FromResult(new DeletionCounts(entries.Count, WithoutChoice: 3));
        }
    }
}