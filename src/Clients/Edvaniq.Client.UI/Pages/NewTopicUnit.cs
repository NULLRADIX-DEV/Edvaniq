namespace Edvaniq.Client.UI.Pages;

// What SummaryView tells a caller (#358): still coming, there, not there for now (failed, limited, no material, slow, no
// connection) or the topic is gone.
public enum SummaryState
{
    Pending,
    Ready,
    Unavailable,
    Gone,
}

// How a unit went on this device (#396). SummaryShown is null after a reload, Check without questions.
public sealed record NewTopicUnitResult(bool? SummaryShown, QuizTally? Check);