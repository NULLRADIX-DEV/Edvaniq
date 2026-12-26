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
    [InlineData("\n\nsafe", "safe")]
    [InlineData("unsafe\nS6", "safe")]
    [InlineData("\n\nunsafe\nS11", "unsafe\nrule:harm,review")]
    [InlineData("unsafe\nS4,S6", "unsafe\nrule:sex")]
    [InlineData("unsafe\nS12,S3", "unsafe\nrule:sex")]
    [InlineData("unsafe\nS12", "unsafe\nrule:sex,review")]
    [InlineData("unsafe\nS10,S1", "unsafe\nrule:harm,review")]
    [InlineData("unsafe\nS10", "unsafe\nrule:hate,review")]
    public void Stored_KeepsOnlyTheRule_AndReadsTheSame(string answer, string stored)
    {
        Assert.Equal(stored, ModerationCheck.Stored(answer));
        Assert.Equal(stored, ModerationCheck.Stored(stored));
        var before = ModerationCheck.Read(answer)!;
        var after = ModerationCheck.Read(stored)!;
        Assert.Equal(before.Count == 0, after.Count == 0);
        if (after.Count > 0)
        {
            Assert.Equal(ModerationCheck.FailureOf(before), ModerationCheck.FailureOf(after));
            Assert.Equal(ModerationCheck.HumanReviewPossible(before), ModerationCheck.HumanReviewPossible(after));
        }
    }

    [Theory]
    [InlineData("unsafe\nS1", true)]
    [InlineData("unsafe\nS9,S10,S11,S12", true)]
    [InlineData("unsafe\nS3", false)]
    [InlineData("unsafe\nS12,S4", false)]
    [InlineData("unsafe\nrule:sex", false)]
    [InlineData("unsafe\nrule:harm", false)]
    public void HumanReviewPossible_OnlyWhenNothingRulesItOut(string answer, bool possible) =>
        Assert.Equal(possible, ModerationCheck.HumanReviewPossible(ModerationCheck.Read(answer)!));

    [Theory]
    [InlineData("unsafe\nS11")]
    [InlineData("\n\nunsafe\nS11")]
    public void StoredAnswerWithACode_StillRejects(string old) =>
        Assert.Equal(DocumentFailures.RejectedForHarm, ModerationCheck.FailureOf(ModerationCheck.Read(old)!));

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