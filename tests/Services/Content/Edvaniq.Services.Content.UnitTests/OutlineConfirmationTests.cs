using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

public sealed class OutlineConfirmationTests
{
    [Fact]
    public void Names_LoseExtraSpaces_AndKeepTheirOrder()
    {
        var check = OutlineConfirmation.Check([new("  Die \u0007\t Zelle ", ["Zellkern", " Membran"]), new("Genetik", null)]);

        Assert.Empty(check.Errors);
        Assert.Equal(["Die Zelle: Zellkern, Membran", "Genetik: "], check.Topics!.Select(topic => $"{topic.Name}: {string.Join(", ", topic.Subtopics)}"));
    }

    [Fact]
    public void EveryWrongName_IsReportedWithItsPath()
    {
        var check = OutlineConfirmation.Check(
        [
            new("Zelle", ["Zellkern", " "]),
            new(new string('a', 81), []),
            new("ZELLE", ["Du Wichser"]),
            null,
            new("Genetik", [null]),
        ]);

        Assert.Null(check.Topics);
        Assert.Null(check.Code);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["topics[0].subtopics[1]"] = OutlineConfirmation.BadName,
                ["topics[1].name"] = OutlineConfirmation.BadName,
                ["topics[2].name"] = OutlineConfirmation.DuplicateName,
                ["topics[2].subtopics[0]"] = OutlineConfirmation.InappropriateName,
                ["topics[3]"] = OutlineConfirmation.TopicMissing,
                ["topics[4].subtopics[0]"] = OutlineConfirmation.BadName,
            },
            check.Errors.ToDictionary(error => error.Key, error => Assert.Single(error.Value)));
    }

    [Fact]
    public void Limits_AreInclusive_AndHaveTheirOwnCodes()
    {
        ConfirmedTopic Topic(int number, int subtopics) => new($"T{number}", [.. Enumerable.Range(0, subtopics).Select(sub => $"T{number} U{sub}")]);

        Assert.Equal(20, OutlineConfirmation.Check([.. Enumerable.Range(0, 20).Select(number => Topic(number, 6))]).Topics!.Count);
        var topics = OutlineConfirmation.Check([.. Enumerable.Range(0, 21).Select(number => Topic(number, 0))]);
        var subtopics = OutlineConfirmation.Check([Topic(0, 0), Topic(1, 7)]);

        Assert.Equal((OutlineConfirmation.TooManyTopicsCode, "topics"), (topics.Code, Assert.Single(topics.Errors).Key));
        Assert.Equal((OutlineConfirmation.TooManySubtopicsCode, "topics[1].subtopics"), (subtopics.Code, Assert.Single(subtopics.Errors).Key));
    }

    // Knowledge takes C# and C++ for one topic, the outline doesn't
    [Theory]
    [InlineData("""{"topics":[{"name":"C#","subtopics":[]},{"name":"C++","subtopics":["Zeiger"]},{"name":"Java","subtopics":[]}]}""")]
    [InlineData("""{"topics":[{"name":"Sprachen","subtopics":["C#","C++"]},{"name":"Zelle","subtopics":["Zelle!"]},{"name":"Ä","subtopics":["Ae"]}]}""")]
    public void OutlineOfTheAi_PassesUnchanged(string answer)
    {
        var outline = TopicOutlineGeneration.Read(answer, 8)!;

        var check = OutlineConfirmation.Check([.. outline.Select(topic => new ConfirmedTopic(topic.Name, topic.Subtopics))]);

        Assert.Empty(check.Errors);
        Assert.Equal(TopicOutlineGeneration.Text(outline), TopicOutlineGeneration.Text(check.Topics!));
    }

    [Fact]
    public void NoTopics_AreRefused()
    {
        Assert.Equal("topics", Assert.Single(OutlineConfirmation.Check(null).Errors).Key);
        Assert.Equal("topics", Assert.Single(OutlineConfirmation.Check([]).Errors).Key);
    }

    [Fact]
    public void Outline_IsConfirmedOnce_AndKeepsTheTopicsOfTheAi()
    {
        var outline = Ready();
        var topicsOfTheAi = outline.TopicsJson;
        OutlineTopic[] confirmed = [new("Zelle", ["Membran"])];

        outline.Confirm(confirmed, DateTime.UtcNow);

        Assert.Equal("Zelle", Assert.Single(outline.TopicList()).Name);
        Assert.Equal(topicsOfTheAi, outline.TopicsJson);
        Assert.True(outline.IsConfirmedWith([new("Zelle", ["Membran"])]));
        Assert.False(outline.IsConfirmedWith([new("Zelle", [])]));
        Assert.Throws<InvalidOperationException>(() => outline.Confirm(confirmed, DateTime.UtcNow));
    }

    [Fact]
    public void Lesson_HasOneSectionPerSubtopic_OrOneForTheTopic()
    {
        var outline = Ready();
        var split = new OutlineTopic("Zelle", ["Zellkern", "Membran"]);
        var whole = new OutlineTopic("Genetik", []);

        var first = Lesson.For(outline, 0, split, TextOf(outline, "Zelle"));
        var second = Lesson.For(outline, 1, whole, TextOf(outline, "Genetik"));

        Assert.Equal(["Zellkern", "Membran"], first.Sections().Select(section => section.Name));
        Assert.Equal(["Genetik"], second.Sections().Select(section => section.Name));
        Assert.Equal(3, first.Sections().Concat(second.Sections()).Select(section => section.SectionId).Distinct().Count());
        Assert.Equal((4, 2), (Lesson.GenerationsFor(split), Lesson.GenerationsFor(whole)));
        Assert.Throws<ArgumentException>(() => Lesson.For(outline, 0, whole, Document.Paste("alice", outline.LearningGoalId, "Genetik", "", DateTime.UtcNow)));
    }

    private static Document TextOf(TopicOutline outline, string title) =>
        Document.Paste(outline.OwnerId, outline.LearningGoalId, title, "", DateTime.UtcNow, origin: DocumentOrigin.Synthetic);

    private static TopicOutline Ready()
    {
        var outline = TopicOutline.Request("alice", Guid.NewGuid(), "Biologie", null, 4, false, DateTime.UtcNow);
        outline.Finish([new("Zellen", []), new("Genetik", []), new("Evolution", [])], "Simulated", "outline-1", new string('a', 64), DateTime.UtcNow);
        return outline;
    }
}