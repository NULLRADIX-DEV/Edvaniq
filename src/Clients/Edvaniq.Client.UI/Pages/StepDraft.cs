using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;

namespace Edvaniq.Client.UI.Pages;

// #398: a learning unit past its summary, the run goes on where it stood with the attempts it has
public sealed record UnitDraft(bool SummaryShown, CheckQuestions? Checks, QuestionRun? Run, NewTopicUnitResult? Result);

public sealed record SessionDraft(Guid SessionId, int Step, QuestionDraft? Question = null, UnitDraft? Unit = null);

// #398: what a session step had open when the login ran out, for this very step only
public sealed class StepDraft
{
    private const string Key = nameof(SessionDraft);

    private readonly Drafts drafts;
    private readonly Guid sessionId;
    private readonly int step;
    private bool closed;

    // The step comes from Planning, a draft of any other one is out of date
    public StepDraft(Drafts drafts, Guid sessionId, int step)
    {
        (this.drafts, this.sessionId, this.step) = (drafts, sessionId, step);
        if (Mine is null)
        {
            Forget(drafts);
        }
    }

    private SessionDraft? Mine =>
        drafts.Find<SessionDraft>(Key) is { } draft && draft.SessionId == sessionId && draft.Step == step ? draft : null;

    public static void Forget(Drafts drafts) => drafts.Drop(Key);

    public bool IsFor(Guid session, int current) => (session, current) == (sessionId, step);

    public void Keep(QuestionDraft question) => Keep(draft => draft with { Question = question });

    public void Keep(UnitDraft unit) => Keep(draft => draft with { Unit = unit });

    public SessionDraft? Take()
    {
        var draft = closed ? null : Mine;
        Forget(drafts);
        return draft;
    }

    // The step is over: nothing of it comes back, not even from a view still going away
    public void Close()
    {
        closed = true;
        Forget(drafts);
    }

    // Card and unit go away in any order, each adds its part
    private void Keep(Func<SessionDraft, SessionDraft> add)
    {
        if (!closed)
        {
            drafts.Keep(Key, add(Mine ?? new SessionDraft(sessionId, step)));
        }
    }
}