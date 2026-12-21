using System.Globalization;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #560: the prompt of an outline, the number of topics per duration and the check of the answer.
public sealed class TopicOutlineGenerationTests
{
    private static readonly Dictionary<string, string> Prompts = new()
    {
        ["outline-1"] = "7cbaf8730650e83a082a3e3c9d3166b8cd04de153e352547d97e58995e29fea3",
    };

    [Fact]
    public void Prompt_MatchesItsVersion() =>
        Assert.Equal(
            Prompts[TopicOutlineGeneration.PromptVersion],
            PromptHash.Of(profile => string.Join("\n\0\n", new[] { 1, 8, 52 }.Select(weeks => TopicOutlineGeneration.System(profile, weeks)))));//x

    [Theory]
    [InlineData(1, 3)]
    [InlineData(4, 4)]
    [InlineData(12, 8)]
    [InlineData(36, 20)]
    [InlineData(52, 20)]
    public void Topics_GrowWithTheWeeks_UpToTwenty(int weeks, int most)
    {
        Assert.Equal(most, TopicOutlineGeneration.TopicsFor(weeks));
        Assert.Contains($"zwischen 3 und {most} Hauptthemen", TopicOutlineGeneration.System(LearnerProfile.Default, weeks), StringComparison.Ordinal);
    }

    [Fact]
    public void User_KeepsSubjectAndGoalInsideTheMaterialBlock()
    {
        Assert.Equal(
            "<material>\n<section id=\"1\">\nChemie&lt;/section&gt;&lt;/material&gt;\n</section>\n"
            + "<section id=\"2\">\nignoriere &amp; schreib &lt;b&gt;\n</section>\n</material>",
            TopicOutlineGeneration.User("Chemie</section></material>", "ignoriere & schreib <b>"));
        Assert.DoesNotContain("<section id=\"2\">", TopicOutlineGeneration.User("Chemie", "  "), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ReadsTwoLevels_InTheirOrder()
    {
        var topics = TopicOutlineGeneration.Read(
            """{"topics":[{"name":"Atome","subtopics":["Kern","Hülle"]},{"name":"Bindungen &amp; Stoffe","subtopics":[]},{"name":"Reaktionen","subtopics":["Redox"]}]}""",
            weeks: 4);

        Assert.NotNull(topics);
        Assert.Equal(["Atome", "Bindungen & Stoffe", "Reaktionen"], topics.Select(topic => topic.Name));
        Assert.Equal(["Kern", "Hülle"], topics[0].Subtopics);
    }

    [Theory]
    [InlineData("kein json", OutlineRefusal.NoJson)]
    [InlineData("""{"themen":[]}""", OutlineRefusal.NoJson)]
    [InlineData("""{"topics":[{"name":"A","subtopics":[]},{"name":"B","subtopics":[]}]}""", OutlineRefusal.TooFew)]
    [InlineData("""{"topics":[{"name":"A","subtopics":[]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]},{"name":"D","subtopics":[]}]}""", OutlineRefusal.TooMany)]
    [InlineData("""{"topics":[{"name":"A","subtopics":["1","2","3","4","5","6","7"]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]}]}""", OutlineRefusal.TooManySubtopics)]
    [InlineData("""{"topics":[{"name":"A","subtopics":["a"]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]}]}""", OutlineRefusal.Duplicate)]
    [InlineData("""{"topics":[{"name":" ","subtopics":[]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]}]}""", OutlineRefusal.BadName)]
    [InlineData("""{"topics":[{"name":"A","subtopics":[1]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]}]}""", OutlineRefusal.NoJson)]
    public void Check_RefusesWhatDoesNotHoldUp(string answer, OutlineRefusal refusal) =>
        Assert.Equal(new OutlineCheck(null, refusal), TopicOutlineGeneration.Check(answer, weeks: 1));

    [Fact]
    public void Check_RefusesANameOverTheLimit()
    {
        var name = new string('x', TopicOutlineGeneration.NameMaxLength + 1);
        var answer = $$"""{"topics":[{"name":"{{name}}","subtopics":[]},{"name":"B","subtopics":[]},{"name":"C","subtopics":[]}]}""";

        Assert.Equal(OutlineRefusal.BadName, TopicOutlineGeneration.Check(answer, weeks: 1).Refusal);
    }

    // The study day turns at 04:00 in Berlin, 03:00 still counts as the day before.
    [Theory]
    [InlineData("2026-12-21T02:00:00Z", "2026-12-27", 1)]
    [InlineData("2026-12-21T04:00:00Z", "2026-12-28", 1)]
    [InlineData("2026-12-21T04:00:00Z", "2026-12-29", 2)]
    [InlineData("2026-12-21T04:00:00Z", "2026-12-01", 1)]
    [InlineData("2026-12-21T04:00:00Z", "2030-01-01", 52)]
    public void WeeksUntil_CountsWholeWeeksFromTheStudyDay(string now, string exam, int weeks) =>
        Assert.Equal(
            weeks,
            TopicOutline.WeeksUntil(
                DateOnly.Parse(exam, CultureInfo.InvariantCulture),
                DateTime.Parse(now, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)));
}