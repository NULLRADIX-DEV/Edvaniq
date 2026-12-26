using System.Text;
using System.Text.Json;

namespace Edvaniq.Client.UI.Markdown;

// One element of a formula, with its German reading and a rough width in em.
public sealed record FormulaNode(string Tag, string? Text, IReadOnlyList<FormulaNode> Children, string Spoken, double Width)
{
    // Font sizes shrink in scripts
    private const double ScriptWidth = 0.7;

    public (string Name, string Value)? Attribute { get; init; }

    public static FormulaNode Leaf(string tag, string text, string? spoken = null, double? width = null) =>
        new(tag, text, [], spoken ?? text, width ?? (0.55 * text.Length));

    public static FormulaNode Space(string width) =>
        new("mspace", null, [], "", double.Parse(width[..^2], System.Globalization.CultureInfo.InvariantCulture)) { Attribute = ("width", width) };

    public static FormulaNode Row(IReadOnlyList<FormulaNode> items) =>
        items.Count == 1 ? items[0] : new("mrow", null, items, Join(items.Select(item => item.Spoken)), items.Sum(item => item.Width));

    public static FormulaNode Fraction(FormulaNode top, FormulaNode bottom) =>
        new("mfrac", null, [top, bottom], Closed($"Bruch: {top.Spoken} durch {bottom.Spoken}", "Ende Bruch", top, bottom), Math.Max(top.Width, bottom.Width) + 0.3);

    public static FormulaNode Root(FormulaNode radicand, FormulaNode? index) => index is null
        ? new("msqrt", null, [radicand], Closed($"Wurzel aus {radicand.Spoken}", "Ende Wurzel", radicand), radicand.Width + 1)
        : new("mroot", null, [radicand, index], Closed($"{index.Spoken}. Wurzel aus {radicand.Spoken}", "Ende Wurzel", radicand), radicand.Width + 1);

    // Limits stand below and above, everything else at the lower and upper right.
    public static FormulaNode Scripts(FormulaNode body, FormulaNode? low, FormulaNode? high, bool limits, bool range)
    {
        FormulaNode[] parts = [body, .. low is null ? [] : new[] { low }, .. high is null ? [] : new[] { high }];
        var tag = (low, high) switch
        {
            (not null, not null) => limits ? "munderover" : "msubsup",
            (not null, null) => limits ? "munder" : "msub",
            _ => limits ? "mover" : "msup",
        };
        var spoken = Join(
        [
            body.Spoken,
            low is null ? "" : range ? high is null ? $"für {low.Spoken}" : $"von {low.Spoken}" : $"Index {low.Spoken}",
            high is null ? "" : range ? $"bis {high.Spoken}," : HighSpoken(high),
        ]);
        var scripts = Math.Max(low?.Width ?? 0, high?.Width ?? 0) * ScriptWidth;
        return new(tag, null, parts, spoken, limits ? Math.Max(body.Width, scripts) : body.Width + scripts);
    }

    // What the script builds the elements from: [tag, attributes, text or children].
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            Write(json);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private void Write(Utf8JsonWriter json)
    {
        json.WriteStartArray();
        json.WriteStringValue(Tag);
        json.WriteStartObject();
        if (Attribute is { } attribute)
        {
            json.WriteString(attribute.Name, attribute.Value);
        }

        json.WriteEndObject();
        if (Text is not null)
        {
            json.WriteStringValue(Text);
        }

        foreach (var child in Children)
        {
            child.Write(json);
        }

        json.WriteEndArray();
    }

    private static string HighSpoken(FormulaNode high) => high.Text switch
    {
        "′" => "Strich",
        "″" => "zwei Strich",
        "‴" => "drei Strich",
        "∘" => "Grad",
        _ => Closed($"hoch {high.Spoken}", "Ende Exponent", high),
    };

    // Says where a longer part ends, one sign needs no end
    private static string Closed(string spoken, string end, params FormulaNode[] parts) =>
        parts.All(part => part.Children.Count == 0) ? spoken : $"{spoken}, {end}";

    private static string Join(IEnumerable<string> parts) => string.Join(' ', parts.Where(part => part.Length > 0));
}