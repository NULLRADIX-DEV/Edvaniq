using System.Text.RegularExpressions;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #411: the demo answers hold up as the worker reads them, for every prompt the demo material brings: the topics of each
// document, at least a full pool of questions for each topic, mixed as the prompt asks, and a summary in every length.
// The prompts are built like the worker builds them, a section order of Knowledge doesn't matter.
public partial class DemoReplayTests
{
    private static readonly LearnerProfile Profile = LearnerProfile.Default;

    [Fact]
    public void Answers_AreForTheCurrentPromptVersions() =>
        Assert.Equal(
            new DemoVersions(TopicAnalysis.PromptVersion, QuestionGeneration.PromptVersion, TopicSummaryGeneration.PromptVersion),
            DemoReplay.Versions);

    [Fact]
    public void EveryDocument_GetsItsTopics_EachWithSections()
    {
        var names = new List<string>();
        foreach (var document in DemoMaterial.Documents)
        {
            var (ids, texts) = Sections(document);
            var answer = DemoReplay.Answer(TopicAnalysis.System(Profile), TopicAnalysis.User(texts));

            var topics = TopicAnalysis.Read(Assert.IsType<string>(answer), ids, texts);

            Assert.NotNull(topics);
            Assert.All(topics, topic => Assert.NotEmpty(topic.SectionIds));
            Assert.Equal(ids.Order(), topics.SelectMany(topic => topic.SectionIds).Order());
            names.AddRange(topics.Select(topic => topic.Name));
        }

        Assert.True(names.Count >= 6, $"{names.Count} topics");
        Assert.Equal(DemoReplay.Topics, names);
    }

    [Fact]
    public void EveryTopic_GetsAFullPool_MixedAsAsked()
    {
        foreach (var (name, texts) in TopicMaterial())
        {
            var ids = texts.Select(_ => Guid.NewGuid()).ToList();
            var target = QuestionGeneration.TargetFor(texts);
            foreach (var order in new[] { texts, [.. texts.AsEnumerable().Reverse()] })
            {
                var answer = DemoReplay.Answer(QuestionGeneration.System(Profile, 0, target), QuestionGeneration.User(order));

                // The worker keeps no more than the target.
                var questions = QuestionGeneration.Read(Assert.IsType<string>(answer), ids)?.Take(target).ToList();

                Assert.NotNull(questions);
                Assert.Equal(target, questions.Count);
                Assert.All(Enum.GetValues<QuestionType>(), type => Assert.Contains(questions, question => question.Type == type));
                Assert.Equal([1, 2, 3], questions.Select(question => question.Difficulty).Distinct().Order());
                var pairs = QuestionQuality.SimilarPairs(questions);
                Assert.True(pairs.Count == 0, $"{name}: " + string.Join(" | ", pairs.Select(pair => $"{pair.One.Text} ~ {pair.Other.Text}")));
            }
        }
    }

    // #340: the demo pools bring their cards, all of them through the check.
    [Fact]
    public void EveryTopic_GetsCards_ThatAllHoldUp()
    {
        foreach (var (name, texts) in TopicMaterial())
        {
            var ids = texts.Select(_ => Guid.NewGuid()).ToList();
            var answer = Assert.IsType<string>(DemoReplay.Answer(NewPool(texts), QuestionGeneration.User(texts)));

            var cards = QuestionGeneration.ReadCards(answer, ids);

            Assert.NotNull(cards);
            Assert.True(cards.Count >= QuestionGeneration.MinCards, $"{name}: {cards.Count} cards");
            Assert.Equal(Regex.Matches(answer, "\"front\"").Count, cards.Count);
        }
    }

    // Cards on request get the hand-written ones too, whatever the topic already has
    [Fact]
    public void EveryTopic_AnswersTheRequestForCards()
    {
        foreach (var (name, texts) in TopicMaterial())
        {
            var ids = texts.Select(_ => Guid.NewGuid()).ToList();
            var system = CardGeneration.System(Profile, CardGeneration.CountFor(texts));
            var pool = QuestionGeneration.ReadCards(DemoReplay.Answer(NewPool(texts), QuestionGeneration.User(texts))!, ids)!;

            var cards = CardGeneration.Read(Assert.IsType<string>(DemoReplay.Answer(system, CardGeneration.User(texts, [pool[0].Front]))), ids);

            Assert.True(cards is { Count: >= QuestionGeneration.MinCards }, name);
            Assert.Equal(pool, cards);
        }

        Assert.Null(DemoReplay.Answer(CardGeneration.System(Profile, 3), CardGeneration.User(["Ein ganz anderer Text."], [])));
    }

    // #342: the numbers of the reference run on the hand-written demo pools, a floor so they don't flag good questions.
    [Fact]
    public void DemoPools_HoldUp_ByTheQualityNumbers()
    {
        var tally = new QualityTally();
        foreach (var (_, texts) in TopicMaterial())
        {
            var ids = texts.Select(_ => Guid.NewGuid()).ToList();
            var answer = Assert.IsType<string>(DemoReplay.Answer(NewPool(texts), QuestionGeneration.User(texts)));
            tally.Add(
                QuestionGeneration.Read(answer, ids),
                QuestionGeneration.ReadCards(answer, ids) ?? [],
                ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => texts[pair.index]));
        }

        // A bit below what the demo pools have. The longest option as answer gives it away, the demo keeps that rare.
        Assert.Equal(0, tally.Unusable);
        Assert.True(tally.LongestRight.Rate <= 0.15, $"longest {tally.LongestRight.Rate}");
        Assert.True(tally.Sourced.Rate >= 0.8, $"sourced {tally.Sourced.Rate}");
        Assert.True(tally.Distinct.Rate >= 0.9, $"distinct {tally.Distinct.Rate}");
        Assert.True(tally.Explained.Rate >= 0.8, $"explained {tally.Explained.Rate}");
        Assert.Equal(1, tally.WellFormed.Rate);
        Assert.True(tally.CardsSourced.Rate >= 0.9, $"cards {tally.CardsSourced.Rate}");
        Assert.Equal(0, tally.SimilarPairs);
    }

    [Fact]
    public void EveryTopic_GetsASummaryInEveryLength()
    {
        var failures = new List<string>();
        foreach (var (name, texts) in TopicMaterial())
        {
            var words = texts.Sum(TopicSummaryGeneration.WordCount);
            foreach (var length in Enum.GetValues<SummaryLength>())
            {
                var answer = DemoReplay.Answer(TopicSummaryGeneration.System(Profile, length, words), TopicSummaryGeneration.User(texts));
                var check = answer is null ? null : TopicSummaryGeneration.Check(answer, texts.Count, length, words);
                if (check?.Draft is null)
                {
                    failures.Add($"{name} {length}: {(check is null ? "no answer" : $"{check.Refusal}, {check.Words} words, frame {check.Frame}, material {words}")}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // #353: the code of the material reaches the summary with its lines and its indentation
    [Fact]
    public void BinarySearch_ShowsItsCode_InTheDetailedSummary()
    {
        var (_, texts) = TopicMaterial().Single(topic => topic.Name == "Binäre Suche");
        var words = texts.Sum(TopicSummaryGeneration.WordCount);
        var answer = DemoReplay.Answer(TopicSummaryGeneration.System(Profile, SummaryLength.Detailed, words), TopicSummaryGeneration.User(texts))!;

        var summary = TopicSummaryGeneration.Read(answer, texts.Count, SummaryLength.Detailed, words)!.Text;

        var code = CodeBlock().Match(string.Join("\n", texts).ReplaceLineEndings("\n")).Value;
        Assert.Contains("\n    while links <= rechts:\n        mitte", code, StringComparison.Ordinal);
        Assert.Contains($"\n\n{code}\n\n", summary, StringComparison.Ordinal);
    }

    [GeneratedRegex("```python\n.*?\n```", RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    // A top-up round, other material and an unknown task get nothing: the worker fails them, nothing is made up.
    [Fact]
    public void OtherPrompts_GetNoAnswer()
    {
        var (_, texts) = TopicMaterial().First();

        Assert.Null(DemoReplay.Answer(QuestionGeneration.System(Profile, 15, QuestionGeneration.MaxQuestions), QuestionGeneration.User(texts)));
        Assert.Null(DemoReplay.Answer(QuestionGeneration.System(Profile), QuestionGeneration.User(["Ein ganz anderer Text."])));
        Assert.Null(DemoReplay.Answer("edvaniq:unknown", QuestionGeneration.User(texts)));
    }

    // A new pool's prompt, sized by the material like the worker does.
    private static string NewPool(List<string> texts) => QuestionGeneration.System(Profile, 0, QuestionGeneration.TargetFor(texts));

    private static (List<Guid> Ids, List<string> Texts) Sections(DemoDocument document)
    {
        var spans = SectionSplitter.Split(document.Text);
        return ([.. spans.Select(_ => Guid.NewGuid())], [.. spans.Select(span => document.Text.Substring(span.Start, span.Length))]);
    }

    // The material of each topic, as the topics answer assigns the sections.
    private static IEnumerable<(string Name, List<string> Texts)> TopicMaterial()
    {
        foreach (var document in DemoMaterial.Documents)
        {
            var (ids, texts) = Sections(document);
            var topics = TopicAnalysis.Read(DemoReplay.Answer(TopicAnalysis.System(Profile), TopicAnalysis.User(texts))!, ids, texts)!;
            foreach (var topic in topics)
            {
                yield return (topic.Name, [.. topic.SectionIds.Select(id => texts[ids.IndexOf(id)])]);
            }
        }
    }
}