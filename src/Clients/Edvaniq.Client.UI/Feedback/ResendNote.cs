using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Feedback;

// What a page says after a new link request: never whether an account exists, never a wait.
public static class ResendNote
{
    public static string For(ResendOutcome outcome) => outcome.Result switch
    {
        ResendResult.Sent when outcome.MailDelayed => $"{outcome.Note ?? FeedbackTexts.Login.Resent} {FeedbackTexts.Login.MailDelayed}",
        ResendResult.Sent => outcome.Note ?? FeedbackTexts.Login.Resent,
        ResendResult.Limited => outcome.Note ?? FeedbackTexts.Login.ResendLimited,
        _ => FeedbackTexts.Login.ResendUnavailable,
    };
}