using Bunit;

using Edvaniq.Client.DesignSystem;

namespace Edvaniq.Client.UnitTests;

public sealed class SelectFieldTests : BunitContext
{
    private static readonly ChoiceOption[] Options = [new("a", "Biologie"), new("b", "C# lernen")];

    [Theory]
    [InlineData(null, false, new[] { "Keine Angabe", "Biologie", "C# lernen" })]
    [InlineData(null, true, new[] { "Bitte wählen", "Biologie", "C# lernen" })]
    [InlineData("Alle Lernziele", false, new[] { "Alle Lernziele", "Biologie", "C# lernen" })]
    [InlineData("", false, new[] { "Biologie", "C# lernen" })]
    public void EmptyChoice_SaysWhatItMeans_OrStaysOut(string? emptyText, bool required, string[] shown)
    {
        var field = Render<SelectField>(parameters => parameters
            .Add(select => select.Id, "goal").Add(select => select.Label, "Lernziel").Add(select => select.Options, Options)
            .Add(select => select.EmptyText, emptyText).Add(select => select.Required, required));

        Assert.Equal(shown, field.FindAll("option").Select(option => option.TextContent));
        Assert.False(field.Find("select").HasAttribute("disabled"));
    }

    [Fact]
    public void Disabled_LocksTheSelect()
    {
        var field = Render<SelectField>(parameters => parameters
            .Add(select => select.Id, "goal").Add(select => select.Label, "Lernziel").Add(select => select.Options, Options)
            .Add(select => select.Disabled, true));

        Assert.True(field.Find("select").HasAttribute("disabled"));
    }
}