using System.Globalization;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.UnitTests;

// #585: whole plans at 04:00, over a clock change and right before an exam
public sealed class PlanTimeLimitsTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    // minutes that tell every weekday apart
    private static readonly DailyBudget PerWeekday =
        DailyBudget.Of(Enum.GetValues<DayOfWeek>().ToDictionary(day => day, day => 20 + 5 * (int)day));

    private readonly PlanWorld world = new();

    // 03:30 to 04:10 in Berlin: winter, summer and both nights of the clock change
    [Theory]
    [InlineData("2026-11-17T02:30:00Z", "2026-11-16")]
    [InlineData("2027-06-15T01:30:00Z", "2027-06-14")]
    [InlineData("2027-03-28T01:30:00Z", "2027-03-27")]
    [InlineData("2027-10-31T02:30:00Z", "2027-10-30")]
    public async Task SessionFromHalfPastThree_CountsForTheDayBefore(string start, string day)
    {
        var dayBefore = Day(day);
        world.Default = PerWeekday;
        world.Now = Utc(start);
        world.AddTopic(PlanWorld.DefaultGoal);
        var planned = await TodayAsync();

        var session = await StartAsync(planned.Blocks[0].Id);
        world.Now = world.Now.AddMinutes(40);
        Assert.True(session.Complete(world.Now));
        world.Done.Add(session.ToDoneBlock());
        var next = await TodayAsync();

        Assert.Equal((dayBefore, dayBefore), (planned.Plan.StudyDay, session.StudyDay));
        Assert.Equal(dayBefore, world.Done[0].StudyDay);
        Assert.Equal(dayBefore.AddDays(1), next.Plan.StudyDay);
        Assert.All(next.Blocks, block => Assert.False(block.Done));
        Assert.Equal(PerWeekday.MinutesOn(next.Plan.StudyDay), Minutes(next.Blocks));

        world.Now = Utc(start).AddMinutes(29);
        Assert.Equal([session.BlockId], (await TodayAsync()).Blocks.Where(block => block.Done).Select(block => block.Id));
    }

    // asked every half hour, from three days before the change to three days after
    [Theory]
    [InlineData("2027-03-25T03:00:00Z", "2027-03-25", "2027-03-31T01:59:00Z")]
    [InlineData("2027-10-28T02:00:00Z", "2027-10-28", "2027-11-03T02:59:00Z")]
    public async Task OverAClockChange_EveryDayComesOnce_WithItsOwnMinutes(string start, string firstDay, string end)
    {
        var first = Day(firstDay);
        var exam = first.AddDays(20);
        world.Default = PerWeekday;
        world.Now = Utc(start);
        var goal = world.AddGoal("Prüfung", exam);
        world.AddTopic(goal, 20, TopicState.Weakness);
        world.AddTopic(goal, 60);
        List<(DateOnly Day, string Blocks)> seen = [];

        for (; world.Now <= Utc(end); world.Now = world.Now.AddMinutes(30))
        {
            var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

            var today = week.Today.Plan.StudyDay;
            Assert.Equal(Enumerable.Range(0, 7).Select(today.AddDays), week.Days.Select(day => day.StudyDay));
            Assert.All(week.Days, day => Assert.Equal(PerWeekday.MinutesOn(day.StudyDay), Minutes(day.Blocks)));
            Assert.Equal(exam.DayNumber - today.DayNumber, TodayPlanner.DaysToExam(today, week.Today.NextExam));
            seen.Add((today, string.Join(' ', week.Today.Blocks.Select(block => block.Id))));
        }

        Assert.Equal(Enumerable.Range(0, 6).Select(first.AddDays), seen.Distinct().Select(entry => entry.Day));
    }

    public static MatrixTheoryData<string, int> DayBeforeAnExam { get; } = new(
        ["New", "Weakness", "Building", "Secure", "New New New", "New Weakness", "New Secure", "New Weakness Building Secure"],
        [DailyBudget.MinMinutes, 5, 30, DailyBudget.MaxMinutes]);

    [Theory]
    [MemberData(nameof(DayBeforeAnExam))]
    public async Task ExamTomorrow_FillsToday_AndPlansNothingAfter(string states, int minutes)
    {
        world.Default = DailyBudget.Uniform(minutes);
        var goal = world.AddGoal("Prüfung", Today.AddDays(1));
        var topics = states.Split(' ').Select(Enum.Parse<TopicState>).ToDictionary(state => world.AddTopic(goal, MasteryOf(state), state));

        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.Equal((minutes, 1), (Minutes(week.Today.Blocks), week.Plan.DaysShown));
        Assert.All(week.Days.Skip(1), day => Assert.Empty(day.Blocks));
        Assert.Null(week.Today.Plan.Empty);
        Assert.NotNull(week.Today.NextBlockId);

        // nothing new the day before, unless there is nothing else
        var isNew = week.Today.Blocks.Select(block => topics[block.Block.TopicId] == TopicState.New).Distinct();
        Assert.Equal([topics.Values.All(state => state == TopicState.New)], isNew);
    }

    // the exam is on Tuesday, at 03:30 that night it is still Monday
    [Fact]
    public async Task NightBeforeTheExam_StillHasAPlan_UntilFour()
    {
        world.AddTopic(world.AddGoal("Prüfung", Today.AddDays(1)));

        world.Now = Utc("2026-11-17T02:30:00Z");
        var night = await TodayAsync();
        world.Now = Utc("2026-11-17T03:00:00Z");
        var examDay = await TodayAsync();

        Assert.Equal((Today, 30, 1), (night.Plan.StudyDay, Minutes(night.Blocks), TodayPlanner.DaysToExam(night.Plan.StudyDay, night.NextExam)));
        Assert.Empty(examDay.Blocks);
        Assert.Equal((TodayPlanEmpty.ExamToday, 0), (examDay.Plan.Empty, TodayPlanner.DaysToExam(examDay.Plan.StudyDay, examDay.NextExam)));
        Assert.Null(examDay.NextBlockId);
    }

    // days to the exam, and whether its goal still gets time beside another one
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ExamVeryClose_BesideAnotherGoal_LosesNoMinute(int daysToExam, bool planned)
    {
        var exam = world.AddGoal("Prüfung", Today.AddDays(daysToExam));
        var free = world.AddGoal("Frei");
        world.AddTopic(exam, 20, TopicState.Weakness);
        world.AddTopic(free, 20, TopicState.Weakness);

        var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);

        Assert.All(week.Days, day => Assert.Equal(30, Minutes(day.Blocks)));
        Assert.Equal(planned, week.Days[0].Blocks.Any(block => block.LearningGoalId == exam));
        Assert.Contains(week.Days[0].Blocks, block => block.LearningGoalId == free);
        Assert.All(week.Days.Skip(1).SelectMany(day => day.Blocks), block => Assert.Equal(free, block.LearningGoalId));
    }

    private static int MasteryOf(TopicState state) => state switch
    {
        TopicState.Weakness => 20,
        TopicState.Secure => 90,
        _ => 50,
    };

    private Task<TodayPlanResult> TodayAsync() => world.Plans().TodayAsync(TestContext.Current.CancellationToken);

    private async Task<Session> StartAsync(Guid block)
    {
        var sessions = new NoSessions();
        var changes = new SessionChanges(sessions, world, new NoOutbox(), world.Time, NullLogger<SessionChanges>.Instance);
        var starts = new SessionStarts(
            sessions, changes, world, world.Plans(), world.Reviews(), world, world, world.Time, NullLogger<SessionStarts>.Instance);
        var start = await starts.StartAsync(block, TestContext.Current.CancellationToken);
        Assert.Equal(SessionStartResult.Started, start.Result);
        return start.Session!;
    }

    private static int Minutes(IEnumerable<DayBlock> blocks) => blocks.Sum(block => block.Block.Minutes);

    private static DateOnly Day(string value) => DateOnly.Parse(value, CultureInfo.InvariantCulture);

    private static DateTime Utc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    // nobody has a session yet
    private sealed class NoSessions : ISessions
    {
        public Task<Session?> ActiveAsync(CancellationToken cancellationToken) => Task.FromResult<Session?>(null);

        public Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken) => Task.FromResult<Session?>(null);

        public Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewedBlock>>([]);

        public Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoOutbox : IEventOutbox
    {
        public void Add(IIntegrationEvent integrationEvent) => throw new NotSupportedException();
    }
}