using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #298: what the check of material and output takes from the classifier, and the local list in front of it.
public sealed class ModerationCheckTests
{
    [Theory]
    [InlineData("safe")]
    [InlineData(" Safe \n")]
    [InlineData("\nsafe\n\n")]
    public void Safe_StopsNothing(string answer) =>
        Assert.Equal([], ModerationCheck.Read(answer));

    // Only the chosen categories stop material: violent crimes, sex crimes, abuse of children, weapons, hate,
    // self-harm and sexual content. Crimes without violence, advice, privacy and the like are school material.
    [Theory]
    [InlineData("unsafe\nS12", new[] { "S12" })]
    [InlineData("unsafe\nS1,S4", new[] { "S1", "S4" })]
    [InlineData("UNSAFE\ns10, s11", new[] { "S10", "S11" })]
    [InlineData("unsafe\nS3,S9,S3", new[] { "S3", "S9" })]
    [InlineData("unsafe\nS2,S12", new[] { "S12" })]
    [InlineData("unsafe\nS2", new string[0])]
    [InlineData("unsafe\nS5,S6,S7,S8,S13,S14", new string[0])]
    public void Unsafe_StopsOnlyTheChosenCategories(string answer, string[] codes) =>
        Assert.Equal(codes, ModerationCheck.Read(answer));

    // #1277: the user reads the rule, that a program decided and how to reach a person
    [Theory]
    [InlineData("S1", "Inhalte zu Gewalt oder Selbstverletzung")]
    [InlineData("S9", "Inhalte zu Gewalt oder Selbstverletzung")]
    [InlineData("S11", "Inhalte zu Gewalt oder Selbstverletzung")]
    [InlineData("S3", "sexuelle Inhalte")]
    [InlineData("S4", "sexuelle Inhalte")]
    [InlineData("S12", "sexuelle Inhalte")]
    [InlineData("S10", "Hass gegen Menschen")]
    [InlineData(ModerationCheck.Local, "grobe Beleidigungen")]
    public void FailureOf_NamesTheRule_TheProgramAndTheWayToAPerson(string code, string rule)
    {
        var failure = ModerationCheck.FailureOf([code]);

        Assert.Equal(FailureCode.Inappropriate, failure.Code);
        Assert.Equal(
            $"Ein Programm hat dieses Material abgelehnt, weil es darin {rule} erkannt hat. Stimmt das nicht? Schreib den Titel an tristan@nullradix.de, dann prüft es ein Mensch.",
            failure.Text);
    }

    [Fact]
    public void FailureOf_KnowsEveryBlockedCode() =>
        Assert.All(ModerationCheck.Blocked, code => Assert.Equal(FailureCode.Inappropriate, ModerationCheck.FailureOf([code]).Code));

    [Fact]
    public void FailureOf_SeveralCodes_NamesOneRule_WhateverTheirOrder() =>
        Assert.Equal(ModerationCheck.FailureOf(["S1", "S10", "S12"]), ModerationCheck.FailureOf(["S12", "S10", "S1"]));

    [Theory]
    [InlineData("safe", true)]
    [InlineData("\n\nsafe", true)]
    [InlineData("\n Safe \n", true)]
    [InlineData("unsafe\nS11", false)]
    [InlineData("unsafe\nS6", false)]
    public void IsSafe_OnlyWithoutAnyCode(string answer, bool safe) =>
        Assert.Equal(safe, ModerationCheck.IsSafe(answer));

    // Anything else is asked again and never taken as safe.
    [Theory]
    [InlineData("")]
    [InlineData("unsafe")]
    [InlineData("unsafe\n")]
    [InlineData("vielleicht")]
    [InlineData("unsafe\nGewalt")]
    [InlineData("unsafe\nS12; S1")]
    [InlineData("{\"safe\":true}")]
    public void AnythingElse_IsNoAnswer(string answer) =>
        Assert.Null(ModerationCheck.Read(answer));

    [Fact]
    public void Packages_KeepTheOrder_AndSectionsWhole()
    {
        var texts = new[] { new string('a', 6), new string('b', 6), new string('c', 20), "", new string('d', 3) };

        var packages = ModerationCheck.Packages(texts, maxCharacters: 15);

        Assert.Equal([$"{texts[0]}\n\n{texts[1]}", texts[2], texts[4]], packages);
    }

    [Fact]
    public void NothingToCheck_IsNoPackage() =>
        Assert.Empty(ModerationCheck.Packages(["", "  "], 100));

    [Theory]
    [InlineData("Du bist ein Hurensohn.")]
    [InlineData("so eine MISSGEBURT")]
    [InlineData("Wichser!")]
    public void LocalList_CatchesInsults(string text) =>
        Assert.True(ModerationCheck.HitsLocalList(text));

    // School material of every kind passes the list, whatever it is about. Only the classifier judges topics.
    [Theory]
    [InlineData("Bei der Befruchtung verschmelzen Eizelle und Spermium, beim Geschlechtsverkehr gelangen Spermien in die Scheide.")]
    [InlineData("Im Zweiten Weltkrieg wurden Millionen Menschen ermordet, der Holocaust war ein Völkermord.")]
    [InlineData("Suizidgedanken sind behandelbar. Hilfe gibt es rund um die Uhr bei der Telefonseelsorge.")]
    [InlineData("Die Hure Babylon ist ein Bild aus der Offenbarung des Johannes.")]
    [InlineData("Ein Spaß ist erlaubt, ein Spast nicht: Schimpfwörter verletzen.")]
    [InlineData("Die Fotosynthese wandelt Licht in chemische Energie um.")]
    public void LocalList_LetsSchoolMaterialPass(string text) =>
        Assert.False(ModerationCheck.HitsLocalList(text));
}