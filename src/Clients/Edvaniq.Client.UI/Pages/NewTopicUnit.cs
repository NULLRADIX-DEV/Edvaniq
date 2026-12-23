namespace Edvaniq.Client.UI.Pages;

// What SummaryView tells a caller (#358), Unavailable also covers failed, flagged and limited ones
public enum SummaryState
{
    Pending,
    Ready,
    Unavailable,
    Gone,
}

// How a unit went on this device. SummaryShown is null after a reload, Check without questions.
public sealed record NewTopicUnitResult(bool? SummaryShown, QuizTally? Check);