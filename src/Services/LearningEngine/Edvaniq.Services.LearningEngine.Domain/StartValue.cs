namespace Edvaniq.Services.LearningEngine.Domain;

// Where the mastery of a topic starts. Changing a number here bumps Mastery.RuleVersion.
public static class StartValue
{
    // Narrow on purpose, a first right answer is never a weakness and never secure
    public static double Of(SelfAssessment? assessment) => assessment is null ? Mastery.Start : Of(assessment.Rating);

    public static double Of(int rating) => rating switch
    {
        1 => 42,
        2 => 46,
        3 => Mastery.Start,
        4 => 59,
        5 => 68,
        _ => throw new ArgumentOutOfRangeException(nameof(rating), rating, "A rating goes from 1 to 5."),
    };
}