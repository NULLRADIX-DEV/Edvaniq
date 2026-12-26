namespace Edvaniq.Services.Planning.Domain;

// A topic as the planner sees it. Size is how much there is to learn (e.g. the number of sections), mastery comes from
// LearningEngine (0 to 100). IsNew: not introduced yet (docs/spec/glossary.md#eingeführt), so it gets no review and no
// time in the final phase. False keeps the planner as it was before #369. IsWeakness: LearningEngine says weakness, so
// the topic keeps its learn time when the time is too short (#370). IsFoundation: a topic its subtopics build on
// (docs/spec/glossary.md#grundlage), kept after the weaknesses when the time is too short (#909). Rank: its place in the
// material (#380), ties of the same weight go by it. Equal ranks fall back to the topic id.
public sealed record TopicToPlan(
    Guid TopicId, int Size, int Mastery, bool IsNew = false, bool IsWeakness = false, bool IsFoundation = false, int Rank = 0)
{
    // a topic introduced today is reviewed from tomorrow on
    public bool IntroducedToday { get; init; }

    // a strength is reviewed less often
    public bool IsSecure { get; init; }

    public TopicPast Past { get; init; } = TopicPast.None;

    // today's review is started or done, it stays on this topic
    public bool HasTodaysReview { get; init; }

    // 0 means nothing to learn
    public long Weight => (long)Size * (100 - Mastery);
}