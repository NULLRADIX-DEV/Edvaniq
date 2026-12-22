using System.Globalization;

using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.UnitTests;

public class FsrsTests
{
    private static readonly DateOnly Start = new(2027, 1, 4);

    // Printed by py-fsrs 6.3.4 itself, without learning steps and fuzzing. Never fill in values of the port.
    // One step is days since the last review:rating:stability:difficulty:interval.
    public static TheoryData<string, string> Reference => new()
    {
        {
            "Again",
            """
            0:Again:0.212:6.4133:1
            """
        },
        {
            "Hard",
            """
            0:Hard:1.2931:5.112170705601056:1
            """
        },
        {
            "Good",
            """
            0:Good:2.3065:2.118103970459016:2
            """
        },
        {
            "Easy",
            """
            0:Easy:8.2956:1.0:8
            """
        },
        {
            "always good, on time",
            """
            0:Good:2.3065:2.118103970459016:2
            2:Good:10.964332335820698:2.111214235785395:11
            11:Good:46.28021728755693:2.1043313908464483:46
            46:Good:162.86220163874916:2.0974554287524403:163
            163:Good:497.4471936002745:2.0905863426205262:497
            """
        },
        {
            "always hard, on time",
            """
            0:Hard:1.2931:5.112170705601056:1
            1:Hard:3.2494117658571677:6.7404595108297:3
            3:Hard:6.728346299675288:7.821393497998797:7
            7:Hard:11.916432357612775:8.538967850205447:12
            12:Hard:18.23628830824098:9.015327144165033:18
            """
        },
        {
            "always easy, on time",
            """
            0:Easy:8.2956:1.0:8
            8:Easy:65.62422616189994:1.0:66
            66:Easy:396.7750233497581:1.0:397
            397:Easy:1874.9169554074524:1.0:1875
            """
        },
        {
            "always again, on time",
            """
            0:Again:0.212:6.4133:1
            1:Again:0.10088578982099844:8.806304468856837:1
            1:Again:0.05503453011833104:9.592868765339693:1
            """
        },
        {
            "a lapse in between",
            """
            0:Good:2.3065:2.118103970459016:2
            2:Good:10.964332335820698:2.111214235785395:11
            11:Good:46.28021728755693:2.1043313908464483:46
            46:Again:2.9325804541638116:7.389975788014609:3
            3:Good:7.778225744797728:7.377814181523433:8
            8:Good:18.7816340167913:7.365664736638748:19
            """
        },
        {
            "shortened interval",
            """
            0:Good:2.3065:2.118103970459016:2
            2:Good:10.964332335820698:2.111214235785395:11
            4:Good:26.842751887813186:2.1043313908464483:27
            3:Good:38.277422309136355:2.0974554287524403:38
            2:Easy:52.13114338215923:1.0:52
            """
        },
        {
            "overdue",
            """
            0:Good:2.3065:2.118103970459016:2
            30:Good:37.42063838925624:2.111214235785395:37
            100:Hard:146.97053428468925:4.748284761594571:147
            400:Again:4.946683507529393:8.259025282096594:5
            """
        },
        {
            "same day",
            """
            0:Again:0.212:6.4133:1
            0:Good:0.24668918777567272:6.402115069296838:1
            0:Easy:0.48892083828453853:5.18509795619045:1
            0:Hard:0.48892083828453853:6.788872018180818:1
            0:Again:0.18195512484884221:8.929752437343149:1
            1:Good:0.8942255519883636:8.916051054202644:1
            """
        },
    };

    [Theory]
    [MemberData(nameof(Reference))]
    public void Review_MatchesTheReference(string name, string steps)
    {
        CardMemory? memory = null;
        var day = Start;
        foreach (var step in steps.Split('\n', StringSplitOptions.TrimEntries))
        {
            var fields = step.Split(':');
            day = day.AddDays(int.Parse(fields[0], CultureInfo.InvariantCulture));

            memory = Fsrs.Review(memory, Enum.Parse<CardRating>(fields[1]), day);

            Assert.True(IsClose(fields[2], memory.Stability), $"{name}, {step}: stability {memory.Stability}");
            Assert.True(IsClose(fields[3], memory.Difficulty), $"{name}, {step}: difficulty {memory.Difficulty}");
            Assert.Equal(int.Parse(fields[4], CultureInfo.InvariantCulture), Fsrs.IntervalDays(memory));
            Assert.Equal(day, memory.LastReview);
        }
    }

    [Fact]
    public void NewCard_ComesBackEarlierAfterAgainThanAfterEasy() =>
        Assert.True(IntervalOfNewCard(CardRating.Again) < IntervalOfNewCard(CardRating.Easy));

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void UnknownRating_IsRejected(int rating) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Fsrs.Review(null, (CardRating)rating, Start));

    private static int IntervalOfNewCard(CardRating rating) => Fsrs.IntervalDays(Fsrs.Review(null, rating, Start));

    // The last digits of Pow and Exp may differ between platforms.
    private static bool IsClose(string expected, double actual)
    {
        var value = double.Parse(expected, CultureInfo.InvariantCulture);
        return Math.Abs(actual - value) <= value * 1e-9;
    }
}