using System.Text;

using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #530: which two materials of a goal count as the same.
public sealed class MaterialHashTests
{
    private const string Text = "Licht spaltet Wasser.\n\nDabei entsteht Sauerstoff.";

    [Theory]
    [InlineData("Licht spaltet Wasser.\r\n\r\nDabei entsteht Sauerstoff.")]
    [InlineData("Licht spaltet Wasser.\r\rDabei entsteht Sauerstoff.")]
    [InlineData("  Licht  spaltet\tWasser. \t\n\n\n\n\nDabei entsteht Sauerstoff.\n\n")]
    public void LineEndsBlanksAndEmptyLines_DontCount(string text) => Assert.Equal(MaterialHash.OfText(Text), MaterialHash.OfText(text));

    // The same umlaut composed or as letter plus dot is one text.
    [Fact]
    public void ComposedAndDecomposedLetters_AreTheSame() =>
        Assert.Equal(MaterialHash.OfText("Bl\u00e4tter und gr\u00fcne Pflanzen"), MaterialHash.OfText("Bla\u0308tter und gru\u0308ne Pflanzen"));

    [Theory]
    [InlineData("licht spaltet Wasser.\n\nDabei entsteht Sauerstoff.")]
    [InlineData("Licht spaltet Wasser\n\nDabei entsteht Sauerstoff.")]
    [InlineData("Licht spaltet Wasser.\nDabei entsteht Sauerstoff.")]
    [InlineData("Licht spaltet Wasser.\n\nDabei entsteht Kohlendioxid.")]
    public void CasePunctuationParagraphsAndWords_Count(string text) => Assert.NotEqual(MaterialHash.OfText(Text), MaterialHash.OfText(text));

    [Fact]
    public void Normalize_KeepsOneBlankLineAndTrimsTheEnds() =>
        Assert.Equal("a b\n\nc", MaterialHash.Normalize(" a \t b \r\n\r\n\r\n c \n"));

    // A file with the bytes of a text is still another material than the pasted text.
    [Fact]
    public void FileAndText_OfTheSameContent_DontMatch()
    {
        using var hash = MaterialHash.ForFile();
        hash.AppendData(Encoding.UTF8.GetBytes(Text));

        var file = MaterialHash.Finish(hash);

        Assert.NotEqual(MaterialHash.OfText(Text), file);
        Assert.Equal(MaterialHash.Length, file.Length);
    }

    // Read in pieces or at once, the bytes give one hash.
    [Fact]
    public void FileHash_DoesNotDependOnHowTheBytesCome()
    {
        var bytes = Encoding.UTF8.GetBytes(Text);
        using var whole = MaterialHash.ForFile();
        whole.AppendData(bytes);
        using var pieces = MaterialHash.ForFile();
        pieces.AppendData(bytes.AsSpan(0, 5));
        pieces.AppendData(bytes.AsSpan(5));

        Assert.Equal(MaterialHash.Finish(whole), MaterialHash.Finish(pieces));
    }

    [Fact]
    public void IdentifyBy_TakesOnlyAWholeHash()
    {
        var document = Document.Paste("alice", Guid.NewGuid(), null, Text, DateTime.UtcNow);

        Assert.Throws<ArgumentException>(() => document.IdentifyBy("abc"));
        document.IdentifyBy(MaterialHash.OfText(Text));
        Assert.Equal(MaterialHash.OfText(Text), document.ContentHash);
    }
}