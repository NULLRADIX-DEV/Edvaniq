using System.Globalization;

using Edvaniq.Client.UI.Feedback;

namespace Edvaniq.Client.UI.Pages;

// Whole minutes, rounded down
internal static class StudyTimeText
{
    public static string Short(int seconds) => Split(seconds) switch
    {
        (0, 0) when seconds > 0 => FeedbackTexts.Numbers.UnderAMinute,
        (0, var minutes) => string.Format(CultureInfo.InvariantCulture, FeedbackTexts.Numbers.Minutes, minutes),
        var (hours, minutes) => string.Format(CultureInfo.InvariantCulture, FeedbackTexts.Numbers.Hours, hours, minutes),
    };

    public static string Spoken(int seconds) => Split(seconds) switch
    {
        (0, 0) when seconds > 0 => FeedbackTexts.Numbers.UnderAMinuteSpoken,
        (0, var minutes) => Minutes(minutes),
        var (hours, minutes) => $"{hours} {(hours == 1 ? FeedbackTexts.Numbers.HourSpoken : FeedbackTexts.Numbers.HoursSpoken)} {Minutes(minutes)}",
    };

    private static (int Hours, int Minutes) Split(int seconds) => (seconds / 3600, seconds / 60 % 60);

    private static string Minutes(int minutes) => $"{minutes} {(minutes == 1 ? FeedbackTexts.Plan.Minute : FeedbackTexts.Plan.Minutes)}";
}