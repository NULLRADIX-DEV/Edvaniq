using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.TestData;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #434: the parts the card list and the learning view share
public sealed class CardPartsTests : BunitContext
{
    private static readonly Guid Document = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d");
    private static readonly Guid Section = Guid.Parse("4d5e6f7a-8b9c-4d0e-1f2a-3b4c5d6e7f80");
    private static readonly CardSource Source = new(Document, Section);

    private readonly FakeTopicDirectory directory = new();
    private readonly FakeSources sources = new();

    public CardPartsTests()
    {
        Services.AddSingleton<ISources>(sources);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    public static TheoryData<string> Payloads => [.. HostileText.Payloads, .. HostileText.MarkdownPayloads];

    [Theory]
    [MemberData(nameof(Payloads))]
    public void OwnText_ShowsAsItWasWritten(string text)
    {
        var block = Render<CardTextView>(parameters => parameters.Add(view => view.Text, CardText.Own(text)));
        var inline = Render<CardTextView>(parameters => parameters.Add(view => view.Text, CardText.Own(text)).Add(view => view.Inline, true));

        Assert.Equal(text, block.Find("p.card-plain").TextContent);
        Assert.Equal(text, inline.Find("span.card-plain").TextContent);
        Assert.Empty(block.Find("p.card-plain").Children);
    }

    [Theory]
    [MemberData(nameof(Payloads))]
    public void TextFromTheAi_NeverBecomesMarkup(string text)
    {
        foreach (var card in new[] { CardText.Markdown(text), CardText.Answers(text) })
        {
            Assert.Empty(Render<CardTextView>(parameters => parameters.Add(view => view.Text, card)).FindAll(HostileText.Injected));
        }
    }

    [Fact]
    public void SeveralRightAnswers_BecomeAList()
    {
        var view = Render<CardTextView>(parameters => parameters.Add(view => view.Text, CardText.Answers("Wasser\n**Kohlendioxid**")));

        Assert.Equal(["Wasser", "Kohlendioxid"], view.FindAll("ul.card-answers > li").Select(item => item.TextContent));
        Assert.NotNull(view.Find("li strong"));
    }

    [Fact]
    public void Answer_ShowsExplanationAndSource_WithThePageAtOnce()
    {
        directory.DocumentSections[Document] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Ok([new(Guid.NewGuid(), 0, 1, 1), new(Section, 1, 3, 4)]);

        var answer = Answer(Card(CardOrigins.Generated) with { Explanation = CardText.Markdown("# Darum"), Source = Source });

        Assert.Equal(["Antwort", "Erklärung", "Quelle"], answer.FindAll("h4.card-part").Select(heading => heading.TextContent));
        Assert.Equal("Darum", answer.Find("h5").TextContent);
        Assert.Contains("Skript Biologie, " + FeedbackTexts.Sources.Pages(3, 4), answer.Find(".source-line").TextContent);
        Assert.Empty(sources.Asked);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task LearningTextOfTheAi_StandsBelowTheHeadingOfTheSource(int level)
    {
        const string Own = "# Kern\n\n## Aufbau\n\nText.";
        sources.Answer(new SectionSource(Document, Section, "Kern", SourceFormats.Text, false, Text: Own, Start: 0, Length: Own.Length, Position: 1));
        var origin = Render<CardOrigin>(parameters => parameters
            .Add(view => view.Card, Card(CardOrigins.Generated) with { Source = Source })
            .Add(view => view.Documents, Lookup(DocumentOrigins.Synthetic))
            .Add(view => view.Sections, new SectionLookup(directory))
            .Add(view => view.Level, level));

        await origin.Find(".source-toggle").ClickAsync(new());

        Assert.Equal([$"H{level}", $"H{level + 1}"], origin.FindAll("h1, h2, h3, h4, h5, h6").Select(heading => heading.TagName));
    }

    [Fact]
    public void Answer_WithoutExplanationAndSource_LeavesThemOut()
    {
        var answer = Answer(Card(CardOrigins.Own));

        Assert.Equal("Antwort", Assert.Single(answer.FindAll(".card-part")).TextContent);
        Assert.Empty(directory.DocumentSectionCalls);
    }

    // The page is only a hint, the source itself still opens
    [Fact]
    public void Answer_WithoutThePlace_StillNamesTheDocument()
    {
        directory.DocumentSections[Document] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Failed();

        var answer = Answer(Card(CardOrigins.Mistake) with { Source = Source });

        Assert.Equal("Skript Biologie", answer.Find(".source-line").TextContent.Trim());
        Assert.NotNull(answer.Find(".source-toggle"));
    }

    // The learning view shows one card after the other in the same component
    [Fact]
    public async Task LateAnswerForTheCardBefore_DoesNotReachTheNextOne()
    {
        var otherDocument = Guid.NewGuid();
        var otherSection = Guid.NewGuid();
        directory.DocumentSections[Document] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Ok([new(Section, 0, 3, 3)]);
        directory.DocumentSections[otherDocument] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Ok([new(otherSection, 0, 8, 8)]);
        var gate = directory.SectionGates[Document] = new TaskCompletionSource();
        var answer = Answer(Card(CardOrigins.Generated) with { Source = Source });

        answer.Render(parameters => parameters.Add(view => view.Card, Card(CardOrigins.Generated) with { Source = new(otherDocument, otherSection) }));
        Assert.Equal((8, 8), Pages(answer));
        await answer.InvokeAsync(gate.SetResult);
        answer.Render();

        Assert.Equal((8, 8), Pages(answer));
    }

    [Fact]
    public async Task LateLabelOfTheCardBefore_DoesNotReachTheNextOne()
    {
        var gate = new TaskCompletionSource();
        var material = new FakeLearningMaterial { ListGate = gate }.Documents(Skript(DocumentOrigins.Demo));
        var note = Render<CardAiNote>(parameters => parameters
            .Add(view => view.Card, Card(CardOrigins.Generated) with { Source = Source })
            .Add(view => view.Documents, new DocumentLookup(material)));

        note.Render(parameters => parameters.Add(view => view.Card, Card(CardOrigins.Generated)));
        await note.InvokeAsync(gate.SetResult);
        note.Render();

        Assert.Equal(FeedbackTexts.Sources.AiGenerated, note.Find(".ai-label").TextContent);
    }

    // A card that closes while its call runs takes nothing away from the others
    [Fact]
    public async Task CallOfAClosedCard_StillAnswersTheNextOne()
    {
        var gate = directory.SectionGates[Document] = new TaskCompletionSource();
        var documents = new TaskCompletionSource();
        var sections = new SectionLookup(directory);
        var lookup = new DocumentLookup(new FakeLearningMaterial { ListGate = documents }.Documents(Skript()));
        using var closed = new CancellationTokenSource();
        var firstPlace = sections.ListAsync(Document, closed.Token);
        var firstTitle = lookup.ListAsync(closed.Token);

        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstPlace);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstTitle);
        gate.SetResult();
        documents.SetResult();

        Assert.Equal(CallResult.Ok, (await sections.ListAsync(Document, Xunit.TestContext.Current.CancellationToken)).Result);
        Assert.Equal(CallResult.Ok, (await lookup.ListAsync(Xunit.TestContext.Current.CancellationToken)).Result);
        Assert.Equal([Document], directory.DocumentSectionCalls);
    }

    [Fact]
    public async Task Sections_AreAskedOncePerDocument_AndAgainAfterAFailure()
    {
        var lookup = new SectionLookup(directory);
        directory.DocumentSections[Document] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Failed();
        await lookup.ListAsync(Document, Xunit.TestContext.Current.CancellationToken);
        directory.DocumentSections[Document] = CallOutcome<IReadOnlyList<DocumentSectionInfo>>.Ok([]);

        await lookup.ListAsync(Document, Xunit.TestContext.Current.CancellationToken);
        await lookup.ListAsync(Document, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal([Document, Document], directory.DocumentSectionCalls);
    }

    [Theory]
    [InlineData(CardOrigins.Generated, null, FeedbackTexts.Sources.AiGenerated)]
    [InlineData(CardOrigins.Mistake, null, FeedbackTexts.Sources.AiGenerated)]
    [InlineData("later", null, FeedbackTexts.Sources.AiGenerated)]
    [InlineData(CardOrigins.Generated, DocumentOrigins.Synthetic, FeedbackTexts.Sources.AiWithoutMaterial)]
    [InlineData(CardOrigins.Generated, DocumentOrigins.Demo, FeedbackTexts.Sources.AiFromDemo)]
    public void AiText_HasItsLabel(string origin, string? documentOrigin, string label)
    {
        var note = Note(Card(origin) with { Source = Source }, documentOrigin);

        Assert.Equal(label, note.Find(".ai-label").TextContent);
    }

    [Fact]
    public void OwnCard_HasNoLabel() => Assert.Empty(Note(Card(CardOrigins.Own)).FindAll(".ai-note"));

    [Theory]
    [InlineData(CardOrigins.Generated, true)]
    [InlineData(CardOrigins.Mistake, true)]
    [InlineData("later", true)]
    [InlineData(CardOrigins.Own, false)]
    public void Answer_CarriesTheMark_OnlyFromTheAi(string origin, bool marked)
    {
        var answer = Answer(Card(origin) with { Explanation = CardText.Markdown("Darum"), Source = Source, TextChanged = true });

        Assert.Equal(marked ? ["Hinten", "Darum"] : [], answer.FindAll("[data-ai-generated=true]").Select(part => part.TextContent.Trim()));
        Assert.Equal(marked ? 2 : 0, answer.FindAll("[data-ai-generated]").Count);
    }

    // Whoever learns sees the front first, nothing around it may give the answer away
    [Fact]
    public void FrontAndLabel_SayNothingOfTheAnswer()
    {
        var card = Card(CardOrigins.Generated) with { Explanation = CardText.Markdown("Geheime Erklärung"), Source = Source };

        var html = Render<CardTextView>(parameters => parameters.Add(view => view.Text, card.Front)).Markup + Note(card).Markup;

        Assert.Contains("Vorne", html);
        Assert.All(["Hinten", "Geheime", "Skript", Document.ToString(), Section.ToString(), card.TopicId.ToString()], secret => Assert.DoesNotContain(secret, html));
    }

    private IRenderedComponent<CardAnswer> Answer(CardInfo card) => Render<CardAnswer>(parameters => parameters
        .Add(answer => answer.Card, card)
        .Add(answer => answer.Documents, Lookup())
        .Add(answer => answer.Sections, new SectionLookup(directory)));

    private IRenderedComponent<CardAiNote> Note(CardInfo card, string? documentOrigin = null) => Render<CardAiNote>(parameters => parameters
        .Add(note => note.Card, card)
        .Add(note => note.Documents, Lookup(documentOrigin)));

    private static (int?, int?) Pages(IRenderedComponent<CardAnswer> answer)
    {
        var source = answer.FindComponent<SourceView>().Instance;
        return (source.PageFrom, source.PageTo);
    }

    private static DocumentLookup Lookup(string? origin = null) => new(new FakeLearningMaterial().Documents(Skript(origin)));

    private static DocumentInfo Skript(string? origin = null) =>
        new DocumentInfo(Document, "Skript Biologie", DocumentStatus.Ready, DateTimeOffset.UnixEpoch, Source: DocumentSource.File) with { Origin = origin };

    private static CardInfo Card(string origin) =>
        new(Guid.NewGuid(), Guid.NewGuid(), CardText.Markdown("Vorne"), CardText.Markdown("Hinten"), origin);
}