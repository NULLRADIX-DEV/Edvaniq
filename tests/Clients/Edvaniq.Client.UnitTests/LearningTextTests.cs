using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

public sealed class LearningTextTests
{
    [Theory]
    [InlineData("# Kern\n\nDer Kern steuert.", "Der Kern steuert.")]
    [InlineData("# Kern\n\n# Aufbau\n\nText.", "# Aufbau\n\nText.")]
    [InlineData("Der Kern steuert.", "Der Kern steuert.")]
    [InlineData("## Aufbau\n\nText.", "## Aufbau\n\nText.")]
    [InlineData("# Kern\nDirekt darunter.", "# Kern\nDirekt darunter.")]
    [InlineData("# Kern", "# Kern")]
    [InlineData("#Kern\n\nText.", "#Kern\n\nText.")]
    [InlineData("Erst Text.\n\n# Kern\n\nMehr.", "Erst Text.\n\n# Kern\n\nMehr.")]
    public void OnlyANameLineOnTop_GoesAway(string section, string shown) =>
        Assert.Equal((MarkdownText)shown, LearningText.Of(Source(section, null, null)));

    [Fact]
    public void Neighbours_StayOut() =>
        Assert.Equal((MarkdownText)"Der Kern steuert.", LearningText.Of(Source("Vorher.\n\n# Kern\n\nDer Kern steuert.\n\n# Membran", 9, 25)));

    private static SectionSource Source(string text, int? start, int? length) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Zelle", SourceFormats.Text, false, Text: text, Start: start, Length: length);
}