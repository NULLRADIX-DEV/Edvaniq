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
        Assert.Contains(
            "Beendete Sessions und erledigte Blöcke deines Tagesplans löscht Edvaniq nach 12 Monaten. "
            + "Den gespeicherten Plan vergangener Tage löscht Edvaniq nach 14 Tagen.",
            text);
    }

    // #562: released word for word
    [Fact]
    public void Notice_SaysWhatAnOutlineKeeps_AndWhatTheAiServiceGets()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(
            "Lässt du dir ein Themengerüst vorschlagen, speichert Edvaniq dein Fach, dein Ziel, deine Zeit in Wochen und die Themen in deinem Konto, bis du dein Konto löschst. "
            + "An den KI-Dienst übermittelt Edvaniq dafür Fach, Ziel und Wochen und die Stufe und Sprache deines Lernziels. "
            + "Übernimmst du die Themen, übermittelt Edvaniq ihm auch die Namen der Themen, auch die von dir geänderten, zusammen mit Fach, Stufe und Sprache. "
            + "Daraus entstehen Lerntexte, die Edvaniq wie einen eingefügten Text speichert und auswertet. "
            + "Schreib deshalb nichts Persönliches in Fach, Ziel und Themen.",
            text);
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
            + "Löschst du das Material, löscht Edvaniq auch die Karten daraus. "
            + "Karten, die du selbst schreibst, gehen nicht an den KI-Dienst. "
            + "Löschst du Material und fällt damit ihr Thema weg, entscheidest du, ob sie bleiben.",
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

    // #482: released word for word
    [Theory]
    [InlineData("Wer es zu oft falsch versucht, muss bis zu 15 Minuten warten.")]
    [InlineData("Wer in kurzer Zeit zu viele Anfragen schickt, wird für eine Weile gesperrt, beim nächsten Mal länger. Die IP-Adresse steht dann in der Regel bis zu fünf Wochen im Protokoll der Sperren.")]
    [InlineData("Legst du ein Lernziel an, speichert Edvaniq in deinem Konto seinen Namen, die Art und den Termin der Prüfung, Stufe und Sprache und dein Ziel in eigenen Worten, dazu deine Lernzeit je Wochentag. Daraus berechnet Edvaniq deinen Tagesplan. Gespeichert werden der Plan für die nächsten Tage und welche Blöcke du erledigt hast.")]
    [InlineData("Daraus berechnet Edvaniq den Lernstand. Welche Antwort du gewählt hast und wie lange du dafür gebraucht hast, löscht Edvaniq nach 30 Tagen.")]
    [InlineData("Schätzt du ein Thema selbst von 1 bis 5 ein, speichert Edvaniq auch das und berechnet daraus den Startwert deines Lernstands.")]
    [InlineData("Änderst du den Text einer bewerteten Karte oder löschst du sie, speichert Edvaniq, wann das war. Deine Bewertungen von davor zählen dann nicht mehr für den Lernstand.")]
    [InlineData("Bestätigst du deine E-Mail-Adresse nicht, löscht Edvaniq das Konto nach etwa 7 Tagen.")]
    [InlineData("Braucht dein Konto die Erlaubnis deiner Eltern und sie kommt nicht innerhalb von 30 Tagen, löscht Edvaniq das Konto.")]
    [InlineData("Edvaniq speichert auch, an welchem Tag du dich zuletzt angemeldet hast, aber nicht die Uhrzeit. Meldest du dich 12 Monate lang nicht an, löscht Edvaniq dein Konto. Mindestens 30 Tage vorher bekommst du eine Mail. Meldest du dich danach an, bleibt es.")]
    [InlineData("Fehlt die Erlaubnis später, speichert Edvaniq, seit wann, lässt dich nicht mehr hinein und schickt dir eine Mail. Frühestens 30 Tage danach löscht Edvaniq das Konto.")]
    [InlineData("Nimmt deine E-Mail-Adresse über mindestens 30 Tage keine Mails mehr an, löscht Edvaniq das Konto auch ohne diese Ankündigung, ein ungenutztes frühestens nach 15 Monaten.")]
    [InlineData("Sperrt der Betreiber dein Konto, beginnen diese Fristen neu, sobald er es wieder öffnet.")]
    [InlineData("Damit nichts davon versehentlich wieder entsteht, merkt sich Edvaniq noch etwa 30 Tage, dass es das Konto gab, aber ohne Namen, E-Mail-Adresse und Inhalte.")]
    [InlineData("Der KI-Dienst ist OpenRouter in den USA, das Modell führt DeepInfra aus, ebenfalls in den USA. Beide bekommen den Text, aber weder deinen Namen noch deine E-Mail-Adresse oder die Datei. Edvaniq verlangt bei jeder Anfrage, dass sie den Text danach nicht aufbewahren und nicht zum Training nutzen. Eine Ausnahme gibt es: Bei Verdacht auf Missbrauchsdarstellungen von Kindern kann OpenRouter eine Anfrage aufbewahren und melden. Über denselben Dienst prüft Edvaniq Material und Ergebnisse auch auf ungeeignete Inhalte.")]
    [InlineData("auch auf ungeeignete Inhalte. Lehnt ein Programm dabei dein Material ab, speichert Edvaniq den Grund am Dokument, bis du es löschst. Dort steht auch, wie du eine Prüfung durch einen Menschen bekommst. Bittest du um eine Prüfung, liest der Betreiber dafür dein Material in diesem Dokument.")]
    [InlineData("Zu jeder KI-Anfrage speichert Edvaniq etwa 14 Tage lang, zu welchem Konto sie gehört, wofür sie war und wie umfangreich, aber nicht den Inhalt. Für die täglichen Grenzen speichert Edvaniq in deinem Konto, wie viel du auswerten und erstellen lässt.")]
    [InlineData("Verschlüsselte Sicherungskopien liegen bei Backblaze, einem Anbieter aus den USA, in einem Rechenzentrum in der EU. Backblaze kann sie nicht lesen.")]
    [InlineData("ihre Berichtigung, Löschung, eingeschränkte Verarbeitung oder Herausgabe in einem gängigen Format, und du kannst der Verarbeitung widersprechen (Art. 15 bis 18, 20 und 21 DSGVO).")]
    public void Notice_SaysWhatIsKept_AndWhoGetsIt(string sentence)
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(sentence, text);
    }

    // The retention of learning records (Q27, #365).
    [Fact]
    public void Notice_NamesTheRetentionOfLearningRecords()
    {
        var text = string.Join(' ', Render<Privacy>().Find("h1").ParentElement!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains(
            "Lern-Nachweise werden 12 Monate nach der Antwort gelöscht. Danach bleibt je Thema nur der daraus berechnete Lernstand, "
            + "wann du zuletzt geantwortet hast, ob deine letzten drei Antworten richtig waren und wie viele Fragen du im Kurztest richtig "
            + "und wie viele du falsch beantwortet hast.",
            text);
        Assert.Contains("Fällt ein Thema weg, weil du sein Material löschst, löscht Edvaniq auch seine Lern-Nachweise und seinen Lernstand.", text);
        Assert.Contains("Spätestens mit dem Konto wird alles davon gelöscht.", text);
    }
}