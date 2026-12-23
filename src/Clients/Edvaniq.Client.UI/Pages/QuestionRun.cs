using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// A question that comes with what happened to it before: Answered with Correct as it was graded. Fresh ones have neither.
public sealed record RunQuestion(AskedQuestion Asked, bool Answered = false, bool? Correct = null);

// Where a run of questions stands, shared by the block quiz (#357) and the new topic unit (#358). The questions are taken
// once: the card starts afresh whenever it gets another instance, so Current must stay the same object between renders.
public sealed class QuestionRun
{
    private readonly List<Entry> entries;

    public QuestionRun(IEnumerable<RunQuestion> questions)
    {
        entries = [.. questions.Select(question => new Entry(question.Asked, question.Answered)
        {
            Outcome = question.Answered ? question.Correct ?? false : null,
        })];
        Index = NextOpen(0);
    }

    public int Index { get; private set; }

    public int Count => entries.Count;

    public bool IsDone => Index == Count;

    public AskedQuestion Current => entries[Index].Asked;

    // No open question after this one: what was answered before is not asked again.
    public bool IsLast => NextOpen(Index + 1) == Count;

    public QuizTally Tally =>
        new(entries.Count(entry => entry.Outcome == true), entries.Count(entry => entry.Outcome is not null), entries.Count);

    public void Grade(bool correct) => entries[Index].Outcome = correct;

    // #475: a small pool repeats a question, all of them count as reported
    public void Report()
    {
        var question = Current.QuestionId;
        foreach (var entry in entries.Where(entry => entry.Asked.QuestionId == question))
        {
            entry.Reported = true;
        }
    }

    // Reported ones without an answer leave the run here, as Assessment leaves them out after a reload.
    public void MoveOn()
    {
        var next = NextOpen(Index + 1) is var index && index < Count ? entries[index] : null;
        entries.RemoveAll(entry => entry.IsDropped);
        Index = next is null ? Count : entries.IndexOf(next);
    }

    // The first question from here not answered yet, or the end.
    private int NextOpen(int from)
    {
        var next = from;
        while (next < entries.Count && (entries[next].AnsweredBefore || entries[next].IsDropped))
        {
            next++;
        }

        return next;
    }

    private sealed class Entry(AskedQuestion asked, bool answeredBefore)
    {
        public AskedQuestion Asked { get; } = asked;

        public bool AnsweredBefore { get; } = answeredBefore;

        // Null means not answered, a shown solution counts as wrong
        public bool? Outcome { get; set; }

        public bool Reported { get; set; }

        public bool IsDropped => Reported && Outcome is null;
    }
}