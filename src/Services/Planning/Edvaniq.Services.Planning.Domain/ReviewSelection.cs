namespace Edvaniq.Services.Planning.Domain;

// the numbers are a proposal, see docs/architecture.md#wiederholung-zusammenstellen
public static class ReviewSelection
{
    public const int SecondsPerCard = 30;

    public const int SecondsPerQuestion = 60;

    public const int QuestionsPerRefresh = 2;

    // Assessment takes no more in one review
    public const int MaxQuestions = 20;

    // Flashcards takes no more in one call
    public const int MaxCardTopics = 100;

    // one of each source first, then cards, mistakes and topics to refresh fill the rest
    public static ReviewContent Of(int minutes, ReviewCards cards, IReadOnlyList<Guid> mistakes, IReadOnlyList<Guid> decayed)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(mistakes);
        ArgumentNullException.ThrowIfNull(decayed);

        var left = minutes * 60;
        var (cardCount, questions, refresh) = (0, 0, 0);

        bool AddCard() => cardCount < cards.Count && Take(SecondsPerCard, 0) && ++cardCount > 0;
        bool AddQuestion() => questions < mistakes.Count && Take(SecondsPerQuestion, 1) && ++questions > 0;
        bool AddRefresh() => refresh < decayed.Count && Take(SecondsPerQuestion * QuestionsPerRefresh, QuestionsPerRefresh) && ++refresh > 0;

        bool Take(int seconds, int asked)
        {
            if (seconds > left || questions + (refresh * QuestionsPerRefresh) + asked > MaxQuestions)
            {
                return false;
            }

            left -= seconds;
            return true;
        }

        AddCard();
        AddQuestion();
        AddRefresh();
        while (AddCard() || AddQuestion() || AddRefresh())
        {
        }

        return new(
            cardCount,
            cardCount == 0 ? [] : [.. cards.TopicIds.Take(MaxCardTopics)],
            [.. mistakes.Take(questions)],
            [.. decayed.Take(refresh).Select(topic => new ReviewRefresh(topic, QuestionsPerRefresh))]);
    }
}

// Count more questions on a topic whose mastery has decayed
public sealed record ReviewRefresh(Guid TopicId, int Count);

public sealed record ReviewContent(
    int CardLimit, IReadOnlyList<Guid> CardTopicIds, IReadOnlyList<Guid> QuestionIds, IReadOnlyList<ReviewRefresh> Refresh)
{
    public static readonly ReviewContent Empty = new(0, [], [], []);

    // whole minutes, rounded up
    public int Minutes =>
        ((CardLimit * ReviewSelection.SecondsPerCard)
            + ((QuestionIds.Count + Refresh.Sum(topic => topic.Count)) * ReviewSelection.SecondsPerQuestion) + 59) / 60;
}