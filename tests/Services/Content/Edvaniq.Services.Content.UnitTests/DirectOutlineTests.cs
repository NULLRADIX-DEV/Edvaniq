using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #564: an outline from a single topic, either topics to take over or areas to pick from
public sealed class DirectOutlineTests
{
    private static readonly Dictionary<string, string> Prompts = new()
    {
        ["outline-direct-1"] = "2df5b40cecef9a870f6d7cc025ec464b14dd9737712077a40f7385b1c464b3a5",
    };

    private static readonly DateTime Now = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Prompt_MatchesItsVersion() =>
        Assert.Equal(
            Prompts[TopicOutlineGeneration.DirectPromptVersion],
            PromptHash.Of(profile => string.Join("\n\0\n", new[] { true, false }.Select(ask => TopicOutlineGeneration.DirectSystem(profile, ask)))));

    // Three topics with three subtopics each are as much as the learning texts of one day
    [Fact]
    public void MostTopics_FitIntoOneDay()
    {
        var most = new OutlineTopic("Thema", [.. Enumerable.Repeat("Unterthema", TopicOutlineGeneration.MaxDirectSubtopics)]);

        Assert.Equal(GenerationQuota.DefaultLessonGenerationsPerDay, TopicOutlineGeneration.MaxDirectTopics * Lesson.GenerationsFor(most));
    }

    [Fact]
    public void OnlyTheFirstRequest_MayAskBack()
    {
        Assert.True(TopicOutlineGeneration.MayAskBack(Request("Java", null)));
        Assert.False(TopicOutlineGeneration.MayAskBack(Request("Java (Insel)", "Java")));
        Assert.False(TopicOutlineGeneration.MayAskBack(Request("Java", null, direct: false)));
    }

    [Fact]
    public void Check_TakesTopicsOrAreas()
    {
        var topics = TopicOutlineGeneration.CheckDirect("""{"areas":[],"topics":[{"name":"Klassen","subtopics":["Felder"]}]}""", mayAskBack: true);
        var areas = TopicOutlineGeneration.CheckDirect("""{"areas":["Java (Sprache)"," Java (Insel) "],"topics":[]}""", mayAskBack: true);

        Assert.Equal("Klassen", Assert.Single(topics.Topics!).Name);
        Assert.Null(topics.Areas);
        Assert.Equal(["Java (Sprache)", "Java (Insel)"], areas.Areas!);
        Assert.Empty(areas.Topics!);
    }

    [Theory]
    [InlineData("""{"topics":[{"name":"A","subtopics":[]}]}""", OutlineRefusal.NoJson)]
    [InlineData("""{"areas":[1,2],"topics":[]}""", OutlineRefusal.NoJson)]
    [InlineData("""{"areas":[],"topics":[]}""", OutlineRefusal.TooFew)]
    [InlineData("""{"areas":["A"],"topics":[]}""", OutlineRefusal.BadAreas)]
    [InlineData("""{"areas":["A","B","C","D","E"],"topics":[]}""", OutlineRefusal.BadAreas)]
    [InlineData("""{"areas":["A","B"],"topics":[{"name":"C","subtopics":[]}]}""", OutlineRefusal.BadAreas)]
    [InlineData("""{"areas":["A","a"],"topics":[]}""", OutlineRefusal.Duplicate)]
    [InlineData("""{"areas":["A"," "],"topics":[]}""", OutlineRefusal.BadName)]
    [InlineData("""{"areas":[],"topics":[{"name":"A","subtopics":[]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]},{"name":"D","subtopics":[]}]}""", OutlineRefusal.TooMany)]
    [InlineData("""{"areas":[],"topics":[{"name":"A","subtopics":["1","2","3","4"]}]}""", OutlineRefusal.TooManySubtopics)]
    public void Check_RefusesWhatDoesNotHoldUp(string answer, OutlineRefusal refusal) =>
        Assert.Equal((null, refusal), Outcome(TopicOutlineGeneration.CheckDirect(answer, mayAskBack: true)));

    [Fact]
    public void Check_RefusesAreas_OnceOneIsPicked() =>
        Assert.Equal((null, OutlineRefusal.BadAreas), Outcome(TopicOutlineGeneration.CheckDirect("""{"areas":["A","B"],"topics":[]}""", mayAskBack: false)));

    [Fact]
    public void InputHash_TellsDirectApart() =>
        Assert.NotEqual(Hash(direct: false), Hash(direct: true));

    [Fact]
    public void AskingBack_LeavesNothingToConfirm()
    {
        var outline = Request("Java", null);
        outline.AskBack(["Java (Sprache)", "Java (Insel)"], "vendor/model-1", "outline-direct-1", "hash", Now);
        var again = Request("Java", null);

        again.Reuse(outline, Now);

        Assert.Equal((OutlineStatus.Ready, 0), (outline.Status, outline.TopicList().Count));
        Assert.Equal(["Java (Sprache)", "Java (Insel)"], again.AreaList());
        Assert.Throws<InvalidOperationException>(() => outline.Confirm([new OutlineTopic("Klassen", [])], Now));
        Assert.Throws<InvalidOperationException>(() => Request("Java", null, direct: false).AskBack(["A", "B"], "m", "v", "h", Now));
        Assert.Throws<InvalidOperationException>(() => Request("Java", null, direct: false).Reuse(outline, Now));
    }

    private static (IReadOnlyList<OutlineTopic>?, OutlineRefusal?) Outcome(OutlineCheck check) => (check.Topics, check.Refusal);

    private static string Hash(bool direct) => TopicOutlineGeneration.InputHash(
        TopicOutline.Request("alice", Guid.Empty, "Java", null, TopicOutline.DirectWeeks, false, Now, direct), LearnerProfile.Default);

    private static TopicOutline Request(string subject, string? goal, bool direct = true) =>
        TopicOutline.Request("alice", Guid.NewGuid(), subject, goal, TopicOutline.DirectWeeks, false, Now, direct);
}