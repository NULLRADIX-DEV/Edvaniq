using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #563: how a learning text waits, gets written and what it may cost
public sealed class LearningTextTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static readonly OutlineTopic Cell = new("Die Zelle", ["Zellkern", "Membran"]);

    [Fact]
    public void WrittenText_FillsTheAnnouncedSections()
    {
        var (lesson, document) = Waiting();

        var sections = document.TakeLesson(lesson.Sections(), ["Der Kern steuert.", "Die Membran schützt."], Now);

        Assert.Equal((DocumentStatus.Analyzing, (DateTime?)Now, true), (document.Status, document.AnalyzedAt, document.WaitsForQuestions));
        Assert.Equal(lesson.Sections().Select(section => section.SectionId), sections.Select(section => section.Id));
        Assert.Equal([0, 1], sections.Select(section => section.Ordinal));
        Assert.Equal(
            ["# Zellkern\n\nDer Kern steuert.", "# Membran\n\nDie Membran schützt."],
            sections.Select(section => document.Text.Substring(section.Start, section.Length)));
    }

    [Fact]
    public void OnlyAWaitingLearningText_TakesATextOrWaitsForTheQuota()
    {
        var (lesson, document) = Waiting();
        var material = Document.Paste("alice", Guid.NewGuid(), null, "Licht spaltet Wasser.", Now);

        Assert.Throws<InvalidOperationException>(() => material.TakeLesson(lesson.Sections(), ["a", "b"], Now));
        Assert.Throws<InvalidOperationException>(() => material.WaitForQuota(Now));
        Assert.Throws<ArgumentException>(() => document.TakeLesson(lesson.Sections(), ["a"], Now));
        document.TakeLesson(lesson.Sections(), ["a", "b"], Now);
        Assert.Throws<InvalidOperationException>(() => document.TakeLesson(lesson.Sections(), ["a", "b"], Now));
    }

    [Fact]
    public void Outage_KeepsItWaiting_AndTheQuotaCountsAsNone()
    {
        var (_, document) = Waiting();

        document.Postpone(Now, Document.OutageDelays, null);
        Assert.Equal((DocumentStatus.Uploaded, 1), (document.Status, document.AiOutages));
        document.WaitForQuota(Now.AddHours(18));

        Assert.Equal((true, 0, (DateTime?)Now.AddHours(18)), (document.WaitsForLesson, document.AiOutages, document.NextAttemptAt));
    }

    [Fact]
    public void Start_StaysOverACrash_AndEndsWithTheText()
    {
        var (lesson, _) = Waiting();

        lesson.Start(Now);
        lesson.Start(Now.AddHours(1));
        Assert.Equal(Now, lesson.StartedAt);
        lesson.Finish("vendor/model-1", LessonGeneration.PromptVersion);

        Assert.Equal((null, "vendor/model-1", LessonGeneration.PromptVersion, 4), (lesson.StartedAt, lesson.Model, lesson.PromptVersion, lesson.Generations));
    }

    [Fact]
    public void NewNames_AreThoseTheAiDidNotWrite()
    {
        var outline = Outline();

        Assert.Empty(outline.NewNamesOf(new OutlineTopic("Die Zelle", ["Zellkern"])));
        Assert.Equal(["Organe", "Herz"], outline.NewNamesOf(new OutlineTopic("Organe", ["Zellkern", "Herz"])));
    }

    [Theory]
    [InlineData(20, 16, 4, 0, true)]
    [InlineData(20, 17, 4, 0, false)]
    [InlineData(20, 13, 4, 3, true)]
    [InlineData(20, 14, 4, 3, false)]
    [InlineData(3, 0, 4, 0, true)]
    [InlineData(3, 0, 4, 3, false)]
    [InlineData(3, 1, 4, 0, false)]
    public void Quota_KeepsWhatStartedTextsStillNeed(int perDay, int used, int needed, int reserved, bool allowed) =>
        Assert.Equal(allowed, new GenerationQuotaState(perDay, used, Now).Allows(needed, reserved));

    [Fact]
    public void Charge_CountsAsLearningText_OnlyForOne()
    {
        var (_, document) = Waiting();
        var material = Document.Paste("alice", Guid.NewGuid(), null, "Licht spaltet Wasser.", Now);

        Assert.True(GenerationCharge.For(document, Guid.NewGuid(), Now).ForLesson);
        Assert.False(GenerationCharge.For(material, Guid.NewGuid(), Now).ForLesson);
        Assert.False(GenerationCharge.For(Outline(), Now).ForLesson);
    }

    [Theory]
    [InlineData(null, 0, false, LessonWaitReason.Turn, false)]
    [InlineData(60, 0, false, LessonWaitReason.Quota, true)]
    [InlineData(-60, 0, false, LessonWaitReason.Turn, false)]
    [InlineData(2, 1, false, LessonWaitReason.Ai, false)]
    [InlineData(60, 0, true, LessonWaitReason.Ai, false)]
    public void Wait_NamesItsReason_AndAStartOnlyForTheQuota(int? minutes, int outages, bool stopped, LessonWaitReason reason, bool known)
    {
        DateTime? next = minutes is { } value ? Now.AddMinutes(value) : null;

        Assert.Equal(new LessonWait(reason, known ? next : null), LessonState.WaitOf(next, outages, stopped, Now));
    }

    private static (Lesson Lesson, Document Document) Waiting()
    {
        var outline = Outline();
        var document = Document.Paste("alice", outline.LearningGoalId, Cell.Name, "", Now, origin: DocumentOrigin.Synthetic);
        return (Lesson.For(outline, 0, Cell, document), document);
    }

    private static TopicOutline Outline()
    {
        var outline = TopicOutline.Request("alice", Guid.NewGuid(), "Biologie", null, 4, usesTestDouble: false, Now);
        outline.Finish([Cell], "Simulated", TopicOutlineGeneration.PromptVersion, new string('a', MaterialHash.Length), Now);
        return outline;
    }
}