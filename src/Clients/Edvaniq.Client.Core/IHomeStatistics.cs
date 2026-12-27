namespace Edvaniq.Client.Core;

// The numbers on Home (#567), Planning's and LearningEngine's in one answer
public interface IHomeStatistics
{
    Task<CallOutcome<HomeStatistics>> GetAsync(CancellationToken cancellationToken = default);
}

// A part is null while its service doesn't answer
public sealed record HomeStatistics(StudyTime? Time, LearningNumbers? Learning);

public sealed record StudyTime(int TodaySeconds, int WeekSeconds);

// AccuracyPercent is null without any answered question
public sealed record LearningNumbers(
    int AnsweredQuestions, int? AccuracyPercent, IReadOnlyList<TopicProgress> Strongest, IReadOnlyList<TopicProgress> Weakest);