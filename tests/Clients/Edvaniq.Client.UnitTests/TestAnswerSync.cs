using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

internal static class TestAnswerSync
{
    // For a page that shows the mastery next to what the test is about, none is known.
    public static IServiceCollection AddQuietProgress(this IServiceCollection services) =>
        services.AddSingleton<ILearningProgress>(new FakeLearningProgress()).AddSingleton(new AnswerSync(new FakeLearningProgress()));

    // For tests about something else: it asks LearningEngine once and gives up at once, the page shows its hint.
    // A graded question also needs the cards for its button.
    public static IServiceCollection AddQuietAnswerSync(this IServiceCollection services) =>
        services.AddSingleton<ICards>(new FakeCards()).AddSingleton(new AnswerSync(new FakeLearningProgress(), timing: new AnswerSyncTiming(TimeSpan.FromMilliseconds(1), TimeSpan.Zero)));
}