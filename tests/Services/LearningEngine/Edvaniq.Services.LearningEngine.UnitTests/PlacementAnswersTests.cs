using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// #550: answers of the short test are kept but change nothing
public sealed class PlacementAnswersTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Unit = new("00000000-0000-0000-0000-00000000000b");
    private static readonly DateTime Start = new(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc);

    private static readonly List<LearningRecord> Practice =
    [
        Record(1, 1, true, 1), Record(2, 3, true, 3), Record(3, 8, true, 3), Record(4, 9, true, 3, Unit), Record(5, 24, true, 3), Record(6, 25, true, 3),
    ];

    // Before, between and after the others, all wrong
    private static readonly List<LearningRecord> Mixed =
    [
        .. Practice,
        .. new[] { 0, 2, 9, 10, 26, 27, 28 }.Select((day, i) => Record(100 + i, day, false, 3, source: Mode.Placement)),
    ];

    [Fact]
    public void Alone_TheyIntroduceNothing_AndMoveNothing()
    {
        List<LearningRecord> placements = [.. Mixed.Where(record => record.Source == Mode.Placement)];
        var now = Start.AddDays(30);

        Assert.Equal(TopicStates.Assess([], null, now), TopicStates.Assess(placements, null, now));
        Assert.Equal(TopicState.New, TopicStates.Assess(placements, null, now).State);
        Assert.Null(TopicStates.Decayed(placements, null, now));
        Assert.Null(MasteryCarry.Fold(null, Alice, Topic, placements, null).Value);
    }

    [Theory]
    [InlineData(false, 28)]
    [InlineData(false, 60)]
    [InlineData(false, 150)]
    [InlineData(true, 28)]
    [InlineData(true, 60)]
    [InlineData(true, 150)]
    public void MasteryStateDecayAndChange_AreTheSame(bool introduced, int day)
    {
        var introduction = introduced ? TopicIntroduction.Create(Alice, Topic, Unit, Start.AddDays(9), Start.AddDays(8)) : null;
        var now = Start.AddDays(day);

        Assert.Equal(TopicStates.Assess(Practice, introduction, now), TopicStates.Assess(Mixed, introduction, now));
        Assert.Equal(TopicStates.Decayed(Practice, introduction, now), TopicStates.Decayed(Mixed, introduction, now));
        Assert.Equal(MasteryChange.At(Practice, introduction, Start.AddDays(26)), MasteryChange.At(Mixed, introduction, Start.AddDays(26)));
    }

    [Fact]
    public void Carry_IsTheSame()
    {
        var before = Start.AddDays(12);
        var plain = MasteryCarry.Fold(null, Alice, Topic, [.. Practice.Where(record => record.AnsweredAt < before)], null);
        var mixed = MasteryCarry.Fold(null, Alice, Topic, [.. Mixed.Where(record => record.AnsweredAt < before)], null);

        Assert.Equal(plain.FoldFor(null), mixed.FoldFor(null));
        Assert.Equal(
            TopicStates.Assess(Practice.Where(record => record.AnsweredAt >= before), null, Start.AddDays(40), carry: plain),
            TopicStates.Assess(Mixed.Where(record => record.AnsweredAt >= before), null, Start.AddDays(40), carry: mixed));
    }

    private static LearningRecord Record(int number, int day, bool correct, int? difficulty, Guid? session = null, Mode source = Mode.Practice) =>
        LearningRecord.Create(
            new Guid(number, 0, 0, new byte[8]), Alice, Topic, new Guid(number, 1, 0, new byte[8]), session, correct, difficulty, 3000, null,
            source, Start.AddDays(day));
}