using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Feedback;

// #405: which closing text a session gets, the only place with the thresholds of docs/ux-texts.md
public static class SessionResults
{
    public static SessionResult StateOf(SessionReport report) => report switch
    {
        { Completed: false } => SessionResult.Cancelled,
        { Answered: <= 0, Cards: > 0 } => SessionResult.OnlyCards,
        { Answered: <= 0 } => SessionResult.NoQuestions,
        _ when report.Correct >= report.Answered => SessionResult.AllRight,
        _ when report.Correct * 10 >= report.Answered * 9 => SessionResult.VeryGood,
        _ when report.Correct * 10 >= report.Answered * 7 => SessionResult.Good,
        _ when report.Correct * 10 >= report.Answered * 4 => SessionResult.Mixed,
        _ => SessionResult.ManyMistakes,
    };
}