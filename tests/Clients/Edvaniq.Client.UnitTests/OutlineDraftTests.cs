using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

namespace Edvaniq.Client.UnitTests;

// #562: what editing does to a proposal, without a page.
public sealed class OutlineDraftTests
{
    private readonly OutlineDraft draft = new([new("Zelle", ["Kern", "Membran"]), new("Genetik", [])]);

    [Fact]
    public void Untouched_IsTheProposal()
    {
        Assert.False(draft.Changed);
        Assert.False(draft.CanUndo);
        Assert.Equal(["Zelle: Kern, Membran", "Genetik"], Lines());
    }

    [Fact]
    public void AddRenameRemove_KeepTheOrder()
    {
        draft.Add(" Evolution ");
        draft.AddSubtopic(Key("Genetik"), "DNA");
        draft.Rename(Key("Zelle"), "Zellbiologie");
        draft.Rename(Key("Kern"), "Zellkern");
        draft.Remove(Key("Membran"));

        Assert.True(draft.Changed);
        Assert.Equal(["Zellbiologie: Zellkern", "Genetik: DNA", "Evolution"], Lines());
    }

    [Fact]
    public void Undo_BringsATopicBackWithItsSubtopics_WhereItWas()
    {
        draft.Remove(Key("Zelle"));
        Assert.Equal(["Genetik"], Lines());

        draft.Undo();

        Assert.Equal(["Zelle: Kern, Membran", "Genetik"], Lines());
        Assert.False(draft.Changed);
        Assert.False(draft.CanUndo);
    }

    // Or the undo could go over the limit or double a name.
    [Fact]
    public void Undo_EndsWithTheNextChange()
    {
        draft.Remove(Key("Genetik"));
        draft.Add("Genetik");

        Assert.False(draft.CanUndo);
        draft.Undo();
        Assert.Equal(["Zelle: Kern, Membran", "Genetik"], Lines());
    }

    [Fact]
    public void Limits_AreReachedExactlyThere()
    {
        for (var number = draft.Topics.Count + 1; number <= OutlineValues.MaxTopics; number++)
        {
            Assert.False(draft.Full);
            draft.Add($"Thema {number}");
        }

        var topic = Key("Genetik");
        for (var number = 1; number <= OutlineValues.MaxSubtopics; number++)
        {
            Assert.False(draft.Topics[1].Full);
            draft.AddSubtopic(topic, $"Teil {number}");
        }

        Assert.True(draft.Full);
        Assert.True(draft.Topics[1].Full);
    }

    [Theory]
    [InlineData(" ", FeedbackTexts.TopicEditing.NameEmpty)]
    [InlineData("genetik ", FeedbackTexts.Outline.NameTaken)]
    [InlineData("Membran", FeedbackTexts.Outline.NameTaken)]
    [InlineData("Gene", null)]
    public void CheckName_LooksAtTheWholeOutline(string name, string? expected) => Assert.Equal(expected, draft.CheckName(name));

    [Fact]
    public void CheckName_TakesTheLengthOfATopic()
    {
        Assert.Null(draft.CheckName(new string('a', TopicValues.NameMaxLength)));
        Assert.Equal(FeedbackTexts.Goal.TopicTooLong, draft.CheckName(new string('a', TopicValues.NameMaxLength + 1)));
    }

    [Fact]
    public void CheckName_LeavesOutTheTopicItself() => Assert.Null(draft.CheckName("ZELLE", Key("Zelle")));

    // Names that differ only in signs are Content's to judge.
    [Fact]
    public void CheckName_LetsSignsMakeADifference() =>
        Assert.Null(new OutlineDraft([new("C#", [])]).CheckName("C++"));

    [Theory]
    [InlineData(0, null, "Zelle")]
    [InlineData(0, 1, "Membran")]
    [InlineData(2, null, null)]
    [InlineData(1, 0, null)]
    public void KeyAt_FindsTheTopicOfAnError(int topic, int? subtopic, string? name) =>
        Assert.Equal(name is null ? null : Key(name), draft.KeyAt(topic, subtopic));

    [Fact]
    public void EditedState_ComesBackAgainstTheProposal()
    {
        IReadOnlyList<OutlineTopic> proposed = [new("Zelle", [])];

        var back = new OutlineDraft(proposed, [new("Zellen", ["Kern"])]);

        Assert.True(back.Changed);
        Assert.Equal(["Zellen: Kern"], FakeTopicOutlines.Lines(back.ToTopics()));
    }

    private string[] Lines() => FakeTopicOutlines.Lines(draft.ToTopics());

    private int Key(string name) =>
        draft.Topics.Where(topic => topic.Name == name).Select(topic => topic.Key)
            .Concat(draft.Topics.SelectMany(topic => topic.Subtopics).Where(subtopic => subtopic.Name == name).Select(subtopic => subtopic.Key))
            .Single();
}