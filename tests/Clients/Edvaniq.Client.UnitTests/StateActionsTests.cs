using Bunit;

using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Shell;

namespace Edvaniq.Client.UnitTests;

public sealed class StateActionsTests : BunitContext
{
    [Fact]
    public async Task WhileItRuns_TheButtonSaysSo_AndTakesNoSecondPress()
    {
        var rescue = JSInterop.AllowFocusRescue();
        var answer = new TaskCompletionSource();
        var runs = 0;
        var actions = Render<StateActions>(parameters => parameters
            .Add(component => component.ActionText, "Erneut versuchen")
            .Add(component => component.OnAction, () =>
            {
                runs++;
                return answer.Task;
            }));

        var press = actions.Find("button").ClickAsync(new());
        Assert.Equal(FeedbackTexts.Connection.Retrying, actions.Find("button").TextContent);
        Assert.False(actions.Find("button").HasAttribute("disabled"));

        await actions.Find("button").ClickAsync(new());
        Assert.Equal(1, runs);
        Assert.Empty(rescue.Invocations);

        answer.SetResult();
        await press;

        Assert.Equal("Erneut versuchen", actions.Find("button").TextContent);
        Assert.Single(rescue.Invocations);
    }

    [Fact]
    public async Task CallersOwnWords_StayWhileItRuns()
    {
        JSInterop.AllowFocusRescue();
        var answer = new TaskCompletionSource();
        var actions = Render<StateActions>(parameters => parameters
            .Add(component => component.ActionText, "Erneut analysieren")
            .Add(component => component.OnAction, () => answer.Task));

        var press = actions.Find("button").ClickAsync(new());
        actions.Render(parameters => parameters.Add(component => component.ActionText, "Wird gestartet …"));

        Assert.Equal("Wird gestartet …", actions.Find("button").TextContent);
        answer.SetResult();
        await press;
    }
}