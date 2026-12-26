using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #454: a link to a topic opens it in the directory, once
public sealed class TopicTargetTests : BunitContext
{
    private static readonly Guid Upper = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Lower = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid HiddenTopic = Guid.Parse("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f");

    private readonly FakeTopicDirectory directory = new()
    {
        Topics = CallOutcome<IReadOnlyList<TopicInfo>>.Ok(
        [
            new(Upper, "Photosynthese", [new(Lower, "Lichtreaktion")]),
            new(HiddenTopic, "Zellatmung", [], Hidden: true),
        ]),
    };

    [Fact]
    public void Topic_OpensWithTheFocus()
    {
        var page = Open($"{Upper:D}");

        Assert.Equal(["Photosynthese"], OpenTopics(page));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void Subtopic_OpensInsideItsTopic()
    {
        var page = Open($"{Lower:D}");

        Assert.Equal(["Photosynthese", "Lichtreaktion"], OpenTopics(page));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Theory]
    [InlineData("8c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f")]
    [InlineData("11111111-2222-4333-8444-555555555555")]
    [InlineData("<b>kaputt</b>")]
    public void HiddenUnknownOrBroken_ShowsThePlainDirectory(string topic)
    {
        var page = Open(topic);

        Assert.Empty(OpenTopics(page));
        Assert.DoesNotContain("kaputt", page.Markup);
        JSInterop.VerifyNotInvoke("Blazor._internal.domWrapper.focus");
    }

    // The way back finds the plain address, so nothing jumps again.
    [Fact]
    public void TheAddress_LosesTheTopic()
    {
        Open($"{Lower:D}");

        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        Assert.Equal("themen/verzeichnis", navigation.ToBaseRelativePath(navigation.Uri));
        Assert.True(navigation.History.First().Options.ReplaceHistoryEntry);
    }

    private IRenderedComponent<TopicDirectory> Open(string topic)
    {
        var progress = new FakeLearningProgress();
        Services.AddSingleton<ITopicDirectory>(directory);
        Services.AddSingleton<ITopicEntries>(new FakeTopicEntries());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<ICardRequests>(new FakeCardRequests());
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<ILearningProgress>(progress);
        Services.AddSingleton(new AnswerSync(progress));
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        Services.GetRequiredService<NavigationManager>().NavigateTo($"themen/verzeichnis?thema={Uri.EscapeDataString(topic)}");
        return Render<TopicDirectory>();
    }

    private static IEnumerable<string> OpenTopics(IRenderedComponent<TopicDirectory> page) =>
        page.FindAll(".topic-entry button.disclosure[aria-expanded=true]").Select(button => button.TextContent.Trim());
}