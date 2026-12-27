namespace Edvaniq.Services.Planning.Domain;

// One step of a session (docs/spec/glossary.md#session). Empty: nothing to do in it, the client skips it (A60).
// Questions: how many questions the quiz has, null for the other steps.
public sealed record SessionStep(SessionStepKind Kind, bool Empty = false, int? Questions = null);

public enum SessionStepKind
{
    Review,
    IntroductionUnit,
    Quiz,
}

// The fixed order of a session's steps (#377): review first, the introduction unit only for a learn block of a topic
// not introduced yet, then the quiz. A pure function.
public static class SessionSteps
{
    // The quiz of a new topic or a review, the rest of their time goes to other steps
    public const int QuizQuestions = 5;

    // where the unit stands among the steps of a new topic
    public const int IntroductionStep = 1;

    // Assessment takes no more in one quiz
    public const int MaxQuizQuestions = 20;

    // #1267: a learn block of a known topic is all quiz, its review has minutes of its own
    public static int QuestionsFor(Block block, bool topicIsNew)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block.Kind == BlockKind.Learn && !topicIsNew
            ? Math.Clamp(block.Minutes * 60 / TimeNeeds.SecondsPerQuestion, 1, MaxQuizQuestions)
            : QuizQuestions;
    }

    public static IReadOnlyList<SessionStep> For(BlockKind kind, bool topicIsNew, bool reviewIsEmpty, int quizQuestions = QuizQuestions)
    {
        var steps = new List<SessionStep> { new(SessionStepKind.Review, Empty: reviewIsEmpty) };
        if (kind == BlockKind.Learn && topicIsNew)
        {
            steps.Add(new SessionStep(SessionStepKind.IntroductionUnit));
        }

        steps.Add(new SessionStep(SessionStepKind.Quiz, Questions: quizQuestions));
        return steps;
    }
}