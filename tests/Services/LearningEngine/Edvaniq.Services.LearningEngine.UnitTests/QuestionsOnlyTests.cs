using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// Values from before cards counted, they must stay the same without cards
public sealed class QuestionsOnlyTests
{
    private const string Alice = "alice";

    private static readonly Guid Topic = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Unit = new("00000000-0000-0000-0000-00000000000b");
    private static readonly DateTime Start = new(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("all", 0, 78.8058336202, 79, "Building")]
    [InlineData("all", 7, 74.6697888644, 75, "Building")]
    [InlineData("all", 120, 31.2741157975, 31, "Weakness")]
    [InlineData("introduced", 0, 76.5473047968, 77, "Building")]
    [InlineData("introduced", 7, 72.5297966501, 73, "Building")]
    [InlineData("introduced", 120, 30.3778180400, 30, "Weakness")]
    [InlineData("carried", 0, 78.8058336202, 79, "Building")]
    [InlineData("carried", 7, 74.6697888644, 75, "Building")]
    [InlineData("carried", 120, 31.2741157975, 31, "Weakness")]
    [InlineData("errors", 0, 52.7505068495, 53, "Weakness")]
    [InlineData("errors", 7, 49.9819496603, 50, "Weakness")]
    [InlineData("errors", 120, 20.9340525162, 21, "Weakness")]
    public void Standing_IsWhatItWasBeforeCards(string which, int daysLater, double value, int mastery, string state)
    {
        var records = Records();
        var introduction = which == "introduced" ? TopicIntroduction.Create(Alice, Topic, Unit, Start.AddDays(9), Start.AddDays(8)) : null;
        var carry = which == "carried" ? MasteryCarry.Fold(null, Alice, Topic, records[..7], null) : null;
        var rest = which switch
        {
            "carried" => records[7..],
            "errors" => records[..6],
            _ => records,
        };
        var now = rest[^1].AnsweredAt.AddDays(daysLater);
        var counted = introduction is null ? rest : rest.Where(introduction.Counts);

        Assert.Equal(value, Mastery.Of(counted, now, from: carry?.FoldFor(introduction)), tolerance: 1e-9);
        Assert.Equal(new TopicStanding(mastery, Enum.Parse<TopicState>(state)), TopicStates.Assess(rest, introduction, now, carry: carry));
    }

    private static List<LearningRecord> Records() =>
    [
        Record(1, 0, true, 1),
        Record(2, 1, true, null),
        Record(3, 3, true, 3),
        Record(4, 8, true, 3, Unit),
        Record(5, 9, false, 1, Unit),
        Record(6, 10, false, null),
        Record(7, 24, true, 2),
        Record(8, 25, true, 3),
        Record(9, 25, true, null),
        Record(10, 40, true, 2),
    ];

    private static LearningRecord Record(int number, int day, bool correct, int? difficulty, Guid? session = null) =>
        LearningRecord.Create(
            new Guid(number, 0, 0, new byte[8]), Alice, Topic, new Guid(number, 1, 0, new byte[8]), session, correct, difficulty, 3000, null,
            Mode.Practice, Start.AddDays(day));
}