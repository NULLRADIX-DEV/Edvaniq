namespace Edvaniq.Services.Flashcards.Domain;

// FSRS-6, ported from py-fsrs 6.3.4, commit cb8b14e5157d14e7f8e448be2e5cbb933197ff6c.
// MIT, see py-fsrs.LICENSE.txt. Left out: learning steps, fuzzing and the optimizer.
// Why this one: docs/decisions/spaced-repetition.md.
public static class Fsrs
{
    private const double DesiredRetention = 0.9;
    private const int MaxIntervalDays = 36500;
    private const double MinStability = 0.001;
    private const double MinDifficulty = 1;
    private const double MaxDifficulty = 10;

    // The defaults of py-fsrs, in its order. The formulas below use the same indexes.
    private static readonly double[] W =
    [
        0.212, 1.2931, 2.3065, 8.2956, 6.4133, 0.8334, 3.0194, 0.001, 1.8722, 0.1666, 0.796,
        1.4835, 0.0614, 0.2629, 1.6483, 0.6014, 1.8729, 0.5425, 0.0912, 0.0658, 0.1542,
    ];

    private static readonly double Decay = -W[20];
    private static readonly double Factor = Math.Pow(0.9, 1 / Decay) - 1;

    // The study day comes from StudyDay, there is no clock in here. A new card has no memory yet.
    public static CardMemory Review(CardMemory? memory, CardRating rating, DateOnly studyDay)
    {
        if (!Enum.IsDefined(rating))
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "Unknown rating.");
        }

        if (memory is null)
        {
            return new CardMemory(W[(int)rating - 1], Clamp(InitialDifficulty(rating)), studyDay);
        }

        var elapsedDays = studyDay.DayNumber - memory.LastReview.DayNumber;
        var stability = elapsedDays < 1
            ? SameDayStability(memory.Stability, rating)
            : NextStability(memory, rating, elapsedDays);
        return new CardMemory(Math.Max(stability, MinStability), NextDifficulty(memory.Difficulty, rating), studyDay);
    }

    // Whole days until the next review, at least one.
    public static int IntervalDays(CardMemory memory)
    {
        var days = memory.Stability / Factor * (Math.Pow(DesiredRetention, 1 / Decay) - 1);
        return (int)Math.Clamp(Math.Round(days, MidpointRounding.ToEven), 1, MaxIntervalDays);
    }

    private static double NextStability(CardMemory memory, CardRating rating, int elapsedDays)
    {
        var (stability, difficulty, _) = memory;
        var forgotten = 1 - Math.Pow(1 + Factor * elapsedDays / stability, Decay);

        if (rating == CardRating.Again)
        {
            var longTerm = W[11] * Math.Pow(difficulty, -W[12]) * (Math.Pow(stability + 1, W[13]) - 1) * Math.Exp(forgotten * W[14]);
            var shortTerm = stability / Math.Exp(W[17] * W[18]);
            return Math.Min(longTerm, shortTerm);
        }

        var hardPenalty = rating == CardRating.Hard ? W[15] : 1;
        var easyBonus = rating == CardRating.Easy ? W[16] : 1;
        return stability * (1 + Math.Exp(W[8]) * (11 - difficulty) * Math.Pow(stability, -W[9])
            * (Math.Exp(forgotten * W[10]) - 1) * hardPenalty * easyBonus);
    }

    private static double SameDayStability(double stability, CardRating rating)
    {
        var increase = Math.Exp(W[17] * ((int)rating - 3 + W[18])) * Math.Pow(stability, -W[19]);
        return stability * (rating == CardRating.Again ? increase : Math.Max(increase, 1));
    }

    private static double InitialDifficulty(CardRating rating) => W[4] - Math.Exp(W[5] * ((int)rating - 1)) + 1;

    private static double NextDifficulty(double difficulty, CardRating rating)
    {
        var change = -W[6] * ((int)rating - 3);
        var damped = difficulty + (10 - difficulty) * change / 9;
        return Clamp(W[7] * InitialDifficulty(CardRating.Easy) + (1 - W[7]) * damped);
    }

    private static double Clamp(double difficulty) => Math.Clamp(difficulty, MinDifficulty, MaxDifficulty);
}