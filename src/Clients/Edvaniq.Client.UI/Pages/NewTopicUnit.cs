namespace Edvaniq.Client.UI.Pages;

// #358: what SummaryView tells a caller, Unavailable also covers failed and limited ones
public enum SummaryState
{
    Pending,
    Ready,
    Unavailable,

    // #475: reported by its user, here or earlier
    Reported,
    Gone,
}

// How a unit went on this device. SummaryShown is null after a reload, Check without questions.
public sealed record NewTopicUnitResult(bool? SummaryShown, QuizTally? Check);