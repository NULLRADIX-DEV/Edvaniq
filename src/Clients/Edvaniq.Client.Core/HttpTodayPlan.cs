using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Talks to Planning through the web host, which wants a login. The HttpClient carries the base address of the host and
// keeps the session cookie.
public sealed class HttpTodayPlan(HttpClient http) : ITodayPlan
{
    public const string Path = "api/planning/plan/today";

    public Task<CallOutcome<TodayPlan>> GetAsync(CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.GetAsync(Path, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return CallOutcome<TodayPlan>.SignedOut;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return await LimitAnswer.ReadAsync<TodayPlan>(response, cancellationToken);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return CallOutcome<TodayPlan>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(PlanJson.Default.PlanBody, cancellationToken) is { } body
                    ? CallOutcome<TodayPlan>.Ok(body.ToPlan())
                    : CallOutcome<TodayPlan>.Failed();
            },
            cancellationToken);
}

// Kinds and reasons come as strings, so a new one from Planning shows as unknown instead of breaking the page.
internal sealed record PlanBody(
    DateOnly StudyDay,
    IReadOnlyList<BlockBody> Blocks,
    bool MasteryAvailable,
    string? EmptyReason = null,
    IReadOnlyList<Guid>? ShortenedTopicIds = null,
    IReadOnlyList<Guid>? NotReadyTopicIds = null,
    string? DailyGoal = null,
    Guid? NextBlockId = null,
    IReadOnlyList<GoalBody>? LearningGoals = null,
    bool CardsAvailable = true)
{
    public TodayPlan ToPlan() => new(
        StudyDay,
        [.. Blocks.Select(block => block.ToBlock())],
        Blocks.Count > 0 ? null : EmptyOf(EmptyReason),
        MasteryAvailable,
        ShortenedTopicIds ?? [],
        NotReadyTopicIds ?? [],
        DailyGoal switch
        {
            "reached" => Core.DailyGoal.Reached,
            "open" => Core.DailyGoal.Open,
            _ => Core.DailyGoal.None,
        },
        Blocks.Any(block => block.Id is { } id && id == NextBlockId) ? NextBlockId : null)
    {
        Goals = [.. LearningGoals?.Select(goal => goal.ToGoal()) ?? []],
        CardsAvailable = CardsAvailable,
    };

    public static PlanEmpty? EmptyOf(string? reason) => reason switch
    {
        "noTopics" => PlanEmpty.NoTopics,
        "questionsPending" => PlanEmpty.QuestionsPending,
        "allMastered" => PlanEmpty.AllMastered,
        "examToday" => PlanEmpty.ExamToday,
        "examOver" => PlanEmpty.ExamOver,
        _ => null,
    };
}

internal sealed record GoalBody(
    Guid Id,
    string Name,
    DateOnly? ExamDate = null,
    int? DaysToExam = null,
    int? MinutesToday = null,
    OverbookedBody? Overbooked = null)
{
    public PlanGoal ToGoal() => new(Id, Name, ExamDate, DaysToExam) { MinutesToday = MinutesToday, Overbooked = Overbooked?.ToOverbooking() };
}

internal sealed record OverbookedBody(string? Cause = null, IReadOnlyList<Guid>? TopicIds = null)
{
    // A cause this client does not know yet leaves the hint out
    public Overbooking? ToOverbooking() => Cause switch
    {
        "budget" => new(OverbookingCause.Budget, TopicIds ?? []),
        "examTooClose" => new(OverbookingCause.ExamTooClose, TopicIds ?? []),
        _ => null,
    };
}

internal sealed record BlockBody(Guid TopicId, int Minutes, string? Kind = null, bool Done = false, Guid? Id = null, Guid? LearningGoalId = null,
    ReasonBody? Reason = null)
{
    public PlanBlock ToBlock() => new(TopicId, Minutes, Kind switch
    {
        "learn" => BlockKind.Learn,
        "review" => BlockKind.Review,
        _ => null,
    }, Done, Id, LearningGoalId)
    {
        Reason = Reason?.ToReason(),
    };
}

internal sealed record ReasonBody(string? Kind = null, int? DaysToExam = null)
{
    public BlockReason? ToReason() => Kind switch
    {
        "due" => new BlockReason(BlockReasonKind.Due),
        "weakness" => new BlockReason(BlockReasonKind.Weakness),
        "new" => new BlockReason(BlockReasonKind.New),
        "exam" when DaysToExam >= 1 => new BlockReason(BlockReasonKind.Exam, DaysToExam),
        "continue" => new BlockReason(BlockReasonKind.Continue),
        _ => null,
    };
}

// Source-generated for the trimmed browser app. A plan without its day, blocks or mastery flag fails.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(PlanBody))]
internal sealed partial class PlanJson : JsonSerializerContext;