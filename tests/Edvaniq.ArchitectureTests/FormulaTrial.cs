using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Client.UI.Markdown;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Ai;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.ArchitectureTests;

// #1386: counts what the clients can set of the real AI. Costs money, so only with FORMULA_TRIAL_OUTPUT.
public partial class FormulaTrial
{
    private const string Output = "FORMULA_TRIAL_OUTPUT";

    private static readonly LearnerProfile Profile = new(LearnerLevel.UpperSecondary, LearnerProfile.German);

    private static readonly (string Name, string Subject, OutlineTopic Topic, string Text)[] Materials =
    [
        ("Mathematik", "Mathematik", new OutlineTopic("Quadratische Gleichungen und Ableitung", []), """
            Eine quadratische Gleichung hat die Form ax² + bx + c = 0 mit a ≠ 0. Ihre Lösungen liefert die Mitternachtsformel: x ist gleich minus b plus oder minus der Wurzel aus b² − 4ac, geteilt durch 2a. Der Ausdruck b² − 4ac unter der Wurzel heißt Diskriminante. Ist sie positiv, gibt es zwei Lösungen, ist sie null, genau eine, ist sie negativ, keine reelle Lösung.
            Die Ableitung einer Funktion f an der Stelle x ist der Grenzwert des Differenzenquotienten: f(x + h) − f(x), geteilt durch h, für h gegen 0. Für f(x) = x² ergibt sich f'(x) = 2x. Die Summe der ersten n natürlichen Zahlen ist n mal (n + 1), geteilt durch 2. Die Fläche unter dem Graphen von x² zwischen 0 und 1 ist das Integral von x² und hat den Wert ein Drittel.
            """),
        ("Physik", "Physik", new OutlineTopic("Bewegung und Energie", []), """
            Die mittlere Geschwindigkeit ist der zurückgelegte Weg geteilt durch die dafür benötigte Zeit, v = Δs/Δt, gemessen in m/s. Bei gleichmäßig beschleunigter Bewegung aus der Ruhe gilt für den Weg: s ist ein halb mal a mal t². Die Beschleunigung hat die Einheit m/s². Die Fallbeschleunigung beträgt etwa 9,81 m/s².
            Die kinetische Energie eines Körpers ist ein halb mal Masse mal Geschwindigkeit zum Quadrat. Die potentielle Energie ist m · g · h. Ohne Reibung bleibt die Summe beider Energien gleich. Daraus folgt für die Geschwindigkeit nach einem Fall aus der Höhe h: v ist die Wurzel aus 2gh. Die Schwingungsdauer eines Fadenpendels ist 2π mal die Wurzel aus der Länge l geteilt durch g.
            """),
        ("Chemie", "Chemie", new OutlineTopic("Stoffmenge und Säuren", []), """
            Die Stoffmenge n ist die Masse m geteilt durch die molare Masse M, also n = m/M mit der Einheit mol. Die molare Masse von Wasser (H2O) beträgt 18 g/mol, die von Kochsalz (NaCl) 58,4 g/mol. Die Konzentration c ist die Stoffmenge geteilt durch das Volumen in Litern.
            Bei der Verbrennung von Wasserstoff reagieren zwei Moleküle H2 mit einem Molekül O2 zu zwei Molekülen H2O. Gibt man Salzsäure (HCl) in Wasser, entstehen H3O+ und Cl−. Der pH-Wert ist der negative Zehnerlogarithmus der Konzentration der H3O+-Ionen. Die Säurekonstante Ks ist das Produkt der Konzentrationen von H3O+ und A−, geteilt durch die Konzentration von HA.
            """),
        (NoFormulas, "Wirtschaft", new OutlineTopic("Taschengeld und Haushaltsplan", []), """
            Ein Haushaltsplan stellt Einnahmen und Ausgaben gegenüber. Mia bekommt 40 Euro Taschengeld im Monat und verdient mit Babysitten 25 € dazu. Für ein Streaming-Abo zahlt sie 5 $ im Monat, weil der Anbieter in den USA sitzt, ein zweites Abo würde 10 $ kosten. Feste Ausgaben fallen jeden Monat in gleicher Höhe an, veränderliche schwanken.
            Wer regelmäßig einen Teil zurücklegt, kann sich größere Wünsche erfüllen, ohne Schulden zu machen. Ein Puffer hilft bei unerwarteten Ausgaben, etwa wenn das Fahrrad kaputtgeht. Preise in anderen Währungen rechnet man vor dem Kauf um, denn der Kurs ändert sich täglich.
            """),
    ];

    private const string NoFormulas = "Ohne Formeln";

    [Fact]
    public async Task RealAi_WritesFormulasTheClientsCanSet()
    {
        var path = Environment.GetEnvironmentVariable(Output);
        Assert.SkipUnless(path is { Length: > 0 }, $"{Output} is not set, the trial asks a paid AI");

        using var host = Host.CreateApplicationBuilder().AddAi().Build();
        var report = await RunAsync(host.Services.GetRequiredService<IChatClient>(), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(path!, report, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Report_CountsEveryKind()
    {
        var report = await RunAsync(new Canned(), TestContext.Current.CancellationToken);

        Assert.Contains("| Mathematik | Lernkarten | 2 | 1 | 1 | 1 | 0 |", report, StringComparison.Ordinal);
        Assert.Contains(@"- Mathematik, Lernkarten: `$\foo{x}$`", report, StringComparison.Ordinal);
        Assert.Contains($"| {NoFormulas} | Lernkarten | 2 | 1 | 1 | 1 | 2 |", report, StringComparison.Ordinal);
        Assert.Contains("| Mathematik | Zusammenfassung | HttpRequestException |", report, StringComparison.Ordinal);
        Assert.DoesNotContain("geheim", report, StringComparison.Ordinal);
    }

    private static async Task<string> RunAsync(IChatClient ai, CancellationToken cancellationToken)
    {
        var rows = new StringBuilder("| Material | Prompt | Formeln | gesetzt | Quelltext | beschädigt | falsch erkannt |\n|---|---|---|---|---|---|---|\n");
        var shownAsSource = new List<string>();
        var (all, set, calls, unreadable, input, output, cost) = (0, 0, 0, 0, 0L, 0L, (decimal?)0m);
        foreach (var material in Materials)
        {
            foreach (var (name, messages, format) in Prompts(material))
            {
                var texts = new List<string>();
                var answer = await ai.AskAsync(
                    messages, text => TextsOf(text, texts), new StructuredRequest(TimeSpan.FromMinutes(5), format), TimeProvider.System, cancellationToken);
                calls += answer.Attempts;
                unreadable += answer.Tries.Count(attempt => attempt.Outcome == AiTryOutcome.Unusable);
                input += answer.Tries.Sum(attempt => attempt.InputTokens);
                output += answer.Tries.Sum(attempt => attempt.OutputTokens);
                cost = answer.Tries.Aggregate(cost, (sum, attempt) => sum + attempt.Cost);

                // Only the kind of a failure, its message could name the request
                if (answer.Value is null)
                {
                    rows.Append($"| {material.Name} | {name} | {answer.Failure?.GetType().Name ?? "kein JSON"} | | | | |\n");
                    continue;
                }

                var damaged = texts.Count(FormulaText.IsDamaged);
                var formulas = texts.Where(text => !FormulaText.IsDamaged(text)).SelectMany(SourcesOf).ToList();
                var source = formulas.Where(formula => FormulaReader.Read(formula.Trim('$')) is null).ToList();
                rows.Append($"| {material.Name} | {name} | {formulas.Count} | {formulas.Count - source.Count} | {source.Count} | {damaged} | {(material.Name == NoFormulas ? formulas.Count : 0)} |\n");
                shownAsSource.AddRange(source.Select(formula => $"- {material.Name}, {name}: `{formula}`"));
                all += formulas.Count + damaged;
                set += formulas.Count - source.Count;
            }
        }

        return $"""
            # Probelauf Formeln

            Lesbar gesetzt: {set} von {all}{(all == 0 ? "" : $" ({100.0 * set / all:0} %)")}. {calls} Anfragen, davon {unreadable} ohne gültiges JSON, {input} Tokens ein, {output} aus, Kosten: {(cost is { } sum ? $"{sum:0.0000} Dollar" : "unbekannt")}.

            {rows}
            Als Quelltext gezeigt:

            {string.Join('\n', shownAsSource)}
            """;
    }

    private static IEnumerable<(string Name, ChatMessage[] Messages, ChatResponseFormat Format)> Prompts(
        (string Name, string Subject, OutlineTopic Topic, string Text) material)
    {
        string[] sections = [material.Text];
        yield return ("Fragen und Karten", Messages(QuestionGeneration.System(Profile), QuestionGeneration.User(sections)), ContentAi.QuestionsWithCardsFormat);
        yield return ("Lernkarten", Messages(CardGeneration.System(Profile, QuestionGeneration.MaxCards), CardGeneration.User(sections, [])), ContentAi.CardsFormat);
        yield return (
            "Zusammenfassung",
            Messages(
                TopicSummaryGeneration.System(Profile, SummaryLength.Detailed, TopicSummaryGeneration.WordCount(material.Text)),
                TopicSummaryGeneration.User(sections)),
            ContentAi.SummaryFormat);
        yield return ("Lerntext", Messages(LessonGeneration.System(Profile), LessonGeneration.User(material.Subject, material.Topic)), ContentAi.LessonFormat);
    }

    private static ChatMessage[] Messages(string system, string user) => [new(ChatRole.System, system), new(ChatRole.User, user)];

    private static List<string>? TextsOf(string answer, List<string> texts)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            texts.AddRange(Strings(json.RootElement));
            return texts;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Strings(property.Value)),
        _ => [],
    };

    // A command outside the dollar signs shows as source too
    private static IEnumerable<string> SourcesOf(string text)
    {
        var formulas = FormulaText.Of(text).ToList();
        var rest = formulas.Aggregate(text, (left, formula) => left.Replace(formula, " ", StringComparison.Ordinal));
        return formulas.Concat(LooseCommand().Matches(rest).Select(command => command.Value));
    }

    [GeneratedRegex(@"\\[A-Za-z]+")]
    private static partial Regex LooseCommand();

    private sealed class Canned : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            messages.First().Text.StartsWith(TopicSummaryGeneration.Task, StringComparison.Ordinal)
                ? throw new HttpRequestException("geheim")
                : Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant, """{"cards":[{"front":"$\\frac{1}{2}$ und $\\foo{x}$","back":"$\frac{1}{2}$"},{"front":"5 $ oder 10 $","back":"H₂O"}]}""")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}