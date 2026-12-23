using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #494: the host's note answers only the first question of the client
public sealed class PrerenderedLoginTests : BunitContext
{
    private readonly SlowSession session = new();
    private readonly Drafts drafts = new();
    private readonly SessionWatch watch = new();
    private int changes;

    [Fact]
    public void Note_AnswersAtOnce_LikeTheHostWould()
    {
        drafts.Claim("konto-a");
        drafts.Keep("text", "Entwurf");
        watch.Report();
        var state = Create(note: true);

        var first = state.GetAuthenticationStateAsync();

        Assert.True(first.IsCompletedSuccessfully);
        Assert.False(SignedIn(first));
        Assert.Null(drafts.Find<string>("text"));
        Assert.False(watch.Ended);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task WithoutTheNote_TheHostIsAsked(bool? note)
    {
        var state = Create(note);

        var first = state.GetAuthenticationStateAsync();

        Assert.False(first.IsCompleted);
        session.Answer("konto-a");
        await first;
        Assert.True(SignedIn(first));
        Assert.Equal(1, session.Asked);
    }

    // Someone signed in in another tab while this one was loading.
    [Fact]
    public async Task OutdatedNote_GivesWayToTheHost()
    {
        var state = Create(note: true);
        await state.GetAuthenticationStateAsync();

        session.Answer("konto-a");

        Assert.True(SignedIn(state.GetAuthenticationStateAsync()));
        Assert.Equal(1, changes);
        drafts.Keep("text", "Entwurf");
        Assert.NotNull(drafts.Find<string>("text"));
    }

    [Fact]
    public async Task ConfirmedNote_ChangesNothing()
    {
        var state = Create(note: true);
        await state.GetAuthenticationStateAsync();

        session.Answer(null);

        Assert.False(SignedIn(state.GetAuthenticationStateAsync()));
        Assert.Equal((1, 0), (session.Asked, changes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterRefresh_TheNoteIsOver(bool askedBefore)
    {
        var state = Create(note: true);
        if (askedBefore)
        {
            await state.GetAuthenticationStateAsync();
            session.Answer(null);
        }

        var refreshed = state.Refresh();
        Assert.False(refreshed.IsCompleted);
        session.Answer("konto-a");
        await refreshed;

        Assert.True(SignedIn(state.GetAuthenticationStateAsync()));
    }

    // The late answer to the first question belongs to a login that is over.
    [Fact]
    public async Task AfterEnd_NeitherTheNoteNorALateAnswerCounts()
    {
        var state = Create(note: true);
        await state.GetAuthenticationStateAsync();

        state.End();
        session.Answer("konto-a");

        Assert.False(SignedIn(state.GetAuthenticationStateAsync()));
        Assert.Equal((1, 1), (session.Asked, changes));
    }

    private static bool SignedIn(Task<AuthenticationState> state)
    {
        Assert.True(state.IsCompletedSuccessfully);
        return state.Result.User.Identity?.IsAuthenticated == true;
    }

    private SessionAuthenticationState Create(bool? note)
    {
        var prerendered = AddBunitPersistentComponentState();
        if (note is { } value)
        {
            prerendered.Persist(SessionAuthenticationState.NobodySignedIn, value);
        }

        var state = new SessionAuthenticationState(session, drafts, watch, Services.GetRequiredService<PersistentComponentState>());
        state.AuthenticationStateChanged += _ => changes++;
        return state;
    }

    // Answers when the test says so.
    private sealed class SlowSession : IWebSession
    {
        private readonly Queue<TaskCompletionSource<string?>> open = [];

        public int Asked { get; private set; }

        public void Answer(string? account) => open.Dequeue().SetResult(account);

        public Task<string?> AccountAsync(CancellationToken cancellationToken = default)
        {
            Asked++;
            open.Enqueue(new TaskCompletionSource<string?>());
            return open.Last().Task;
        }

        public Task<SignInOutcome> SignInAsync(string name, string password, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> SignOutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}