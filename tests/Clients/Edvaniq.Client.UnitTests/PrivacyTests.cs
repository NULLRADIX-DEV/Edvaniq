using Bunit;

using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

namespace Edvaniq.Client.UnitTests;

// Until the first real users the privacy notice is a draft and says so right under the heading. It names who is
// responsible and leads to the imprint for the address.
public sealed class PrivacyTests : BunitContext
{
    [Fact]
    public void Notice_SaysFirstThatItIsADraft()
    {
        var page = Render<Privacy>();

        var note = page.Find("h1 + [role=note]");
        Assert.StartsWith("Vorläufige Fassung für den Testbetrieb", note.TextContent);
    }

    [Fact]
    public void Notice_NamesTheControllerAndLeadsToTheImprint()
    {
        var page = Render<Privacy>();

        Assert.Equal("tristan@nullradix.de", page.Find("a[href='mailto:tristan@nullradix.de']").TextContent);
        Assert.Equal("Impressum", page.Find($"a[href='{Imprint.Url}']").TextContent);
    }

    [Fact]
    public void Notice_NamesEverythingTheAiMakesFromTheMaterial()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("einen externen KI-Dienst, der daraus Themen, Übungsfragen, Karteikarten und Zusammenfassungen erstellt.", text);
    }

    // The text read from an uploaded file goes to the AI service like a pasted one (#282, Word since #320).
    [Fact]
    public void Notice_SaysTheTextOfUploadedFilesGoesToTheAiService()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("Aus PDF-, Word-, Text- und Markdown-Dateien liest Edvaniq den Text und übermittelt ihn wie einen eingefügten Text an den KI-Dienst", text);
    }

    // Content keeps when and which version of the material confirmation came with each text and file (#278).
    [Fact]
    public void Notice_SaysTheConfirmationIsKept()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("Edvaniq speichert zu jedem Text und jeder Datei, wann du das bestätigt hast und in welcher Fassung dieser Bestätigung.", text);
    }

    // #399: the time in a session and the signal it comes from
    [Fact]
    public void Notice_SaysTheLearningTimeIsKept()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("wann du sie beginnst und beendest und wie lange du darin aktiv lernst.", text);
        Assert.Contains("dass du die Seite gerade benutzt, aber nicht, was du tippst oder anklickst.", text);
    }

    // #443: released word for word
    [Fact]
    public void Notice_SaysWhatACardRatingKeeps()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(
            "Bewertest du eine Karteikarte, speichert Edvaniq in deinem Konto, welche Stufe du gewählt hast, wie lange du dafür gebraucht hast und wann. "
            + "Auch daraus berechnet Edvaniq den Lernstand.",
            text);
    }

    // #475: released word for word
    [Fact]
    public void Notice_SaysWhatAReportKeeps_AndWhoSeesIt()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(
            "Meldest du eine Frage, eine Karteikarte oder eine Zusammenfassung, speichert Edvaniq in deinem Konto, wann du das getan hast und welchen Grund du angegeben hast. "
            + "Zur Prüfung zeigt Edvaniq dem Team den gemeldeten Inhalt und den Grund, aber nicht, wer ihn gemeldet hat.",
            text);
    }

    // #434: what a card keeps, where it comes from and when it goes
    [Fact]
    public void Notice_SaysWhatACardKeeps()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(
            "Karteikarten speichert Edvaniq in deinem Konto, mit Frage, Antwort, Erklärung und der Stelle in deinem Material. "
            + "Der KI-Dienst erstellt sie aus deinem Material, oder du speicherst eine falsch beantwortete Frage als Karte. "
            + "Löschst du das Material, löscht Edvaniq auch die Karten daraus.",
            text);
    }

    // #536: no number for the backups, only what is sure
    [Fact]
    public void Notice_SaysHowToDeleteTheAccount()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("Du kannst dein Konto in den Einstellungen selbst löschen.", text);
        Assert.Contains("deine Lernziele, Texte, Dateien, Karteikarten, Antworten und deinen Lernstand.", text);
        Assert.Contains("In Sicherungskopien bleiben die Daten noch eine Weile, bis die Kopien gelöscht werden.", text);
        Assert.Contains("Interne Nachrichten zwischen den Teilen von Edvaniq, in denen auch Teile deiner Daten stehen können, werden spätestens 7 Tage nach dem Versand gelöscht.", text);
    }

    // The retention of learning records (Q27, #365).
    [Fact]
    public void Notice_NamesTheRetentionOfLearningRecords()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("Lern-Nachweise werden 12 Monate nach der Antwort gelöscht", text);
        Assert.Contains("Fällt ein Thema weg, weil du sein Material löschst, löscht Edvaniq auch seine Lern-Nachweise und seinen Lernstand.", text);
        Assert.Contains("Spätestens mit dem Konto wird alles davon gelöscht.", text);
    }
}