namespace Edvaniq.Services.Content.UnitTests;

public sealed class OutputLanguageTests
{
    [Fact]
    public void GermanQuestion_IsGerman() =>
        Assert.Equal(OutputLanguage.German, OutputLanguage.Of(
            "Welche Teilchen entstehen, wenn Chlorwasserstoff ein Proton an Wasser abgibt? Es entstehen Oxonium-Ionen und Chlorid-Ionen, die Lösung ist Salzsäure."));

    [Fact]
    public void EnglishQuestion_IsEnglish() =>
        Assert.Equal(OutputLanguage.English, OutputLanguage.Of(
            "Which particles are formed when hydrogen chloride gives a proton to water? Oxonium ions and chloride ions are formed, the solution is hydrochloric acid."));

    [Fact]
    public void GermanText_WithEnglishTerms_StaysGerman() =>
        Assert.Equal(OutputLanguage.German, OutputLanguage.Of(
            "Bubble Sort vergleicht im Worst Case jedes Paar, der Swap tauscht zwei Elemente. Die Laufzeit ist quadratisch, wenn das Array falsch herum sortiert ist."));

    [Theory]
    [InlineData("H3O+ und OH−")]
    [InlineData("The pH value")]
    [InlineData("Lackmus färbt sich rot")]
    [InlineData("")]
    public void ShortText_HasNoLanguage(string text) =>
        Assert.Null(OutputLanguage.Of(text));

    [Fact]
    public void Texts_CountTogether_AgainstTheExpectedLanguage()
    {
        string[] english = ["What is the pH value of pure water?", "7", "Pure water is neutral and has a pH value of 7."];
        string[] german = ["Welchen pH-Wert hat reines Wasser?", "7", "Reines Wasser ist neutral, und die Konzentration der Oxonium-Ionen ist so groß wie die der Hydroxid-Ionen."];

        Assert.True(OutputLanguage.IsOtherThan(OutputLanguage.German, english));
        Assert.False(OutputLanguage.IsOtherThan(OutputLanguage.German, german));
        Assert.False(OutputLanguage.IsOtherThan(OutputLanguage.German, ["H2O", "7"]));
    }
}