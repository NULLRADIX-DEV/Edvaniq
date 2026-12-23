namespace Edvaniq.Services.Planning.Domain;

// proposals, the reasons are in docs/architecture.md#zeitbedarf
public static class TimeNeeds
{
    // Flashcards has the same number for its daily limit
    public const int SecondsPerCard = 30;

    public const int SecondsPerQuestion = 60;

    public const int QuizMinutes = SessionSteps.QuizQuestions * SecondsPerQuestion / 60;

    // reading, check questions and the quiz together
    public const int NewTopicMinutes = 15;
}