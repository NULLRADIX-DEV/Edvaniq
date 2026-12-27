using System.Globalization;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Feedback;

// Every feedback text of the app, in one place so the rules in docs/ux-texts.md can be checked against all of them.
// Text from the AI (questions, options, explanations) never goes through here.
public static class FeedbackTexts
{
    private const string InGrip = "Du hast dieses Thema gut im Griff. Die Wiederholung sorgt dafür, dass es so bleibt.";

    public static FeedbackText For(SessionResult result) => result switch
    {
        SessionResult.AllRight => new("Stark, alles richtig.", InGrip),
        SessionResult.VeryGood => new("Stark, fast alles richtig.", InGrip),
        SessionResult.Good => new(
            "Gut gelaufen.",
            "Das meiste sitzt schon. Was noch offen ist, kommt in der Wiederholung wieder dran."),
        SessionResult.Mixed => new(
            "Ein guter Schritt nach vorn.",
            "Einiges sitzt schon, anderes ist noch im Aufbau. Mit den Erklärungen von heute geht es beim nächsten Mal leichter."),
        SessionResult.ManyMistakes => new(
            "Gut, dass du drangeblieben bist.",
            "Bei diesem Thema ist noch vieles neu, und genau dafür ist das Üben da. Die Fragen kommen wieder, und mit den Erklärungen von heute fällt es dir dann leichter."),
        SessionResult.Cancelled => new(
            "Pause gemacht.",
            "Deine Antworten bis hierhin zählen. Wenn du weitermachst, geht es mit den übrigen Fragen weiter."),
        SessionResult.OnlyCards => new(
            "Karten geschafft.",
            "Mit jeder Wiederholung bleiben sie länger im Kopf."),
        SessionResult.NoQuestions => new(
            "Für diese Session gibt es gerade keine Fragen.",
            "Fragen entstehen nach dem Einfügen eines Textes im Hintergrund. Schau später noch einmal vorbei oder wähl ein anderes Thema."),
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
    };

    // Right after one answer in practice.
    public static class Answer
    {
        public const string Right = "Richtig! Gut gemacht.";

        public const string Wrong = "Diesmal nicht richtig.";

        public const string WrongHint = "Mit der Erklärung sitzt es beim nächsten Mal.";

        // Nobody answered, so it's no verdict, even though it counts as wrong.
        public const string Revealed = "Hier ist die Lösung.";

        public const string RevealedHint = "Schau dir die Erklärung in Ruhe an, so bleibt sie hängen.";
    }

    // Keeping a question as a flashcard, below its solution
    public static class SaveCard
    {
        public const string Button = "Als Karte speichern";

        public const string Saving = "Wird gespeichert …";

        public const string Saved = "Als Karte gespeichert";

        public const string Done = "Die Frage ist jetzt eine Karte. Du findest sie unter „Karten“.";

        public const string AlreadySaved = "Zu dieser Frage hast du schon eine Karte.";

        public const string NotThrough = "Die Karte wurde nicht gespeichert.";

        public const string Flagged = "Du hast diese Frage oder ihre Karte gemeldet. Wir prüfen das noch.";

        public const string TooLong = "Diese Frage ist zu lang für eine Karte.";

        public const string Removed = "Diese Karte wurde nach deiner Meldung entfernt. Sie lässt sich nicht neu anlegen.";

        public const string Refused = "Diese Frage lässt sich nicht als Karte speichern.";

        public const string SignedOut = "Die Karte ist nicht gespeichert, weil deine Anmeldung abgelaufen ist.";

        public static string RefusalOf(CardRefusal? refusal) => refusal switch
        {
            CardRefusal.Flagged => Flagged,
            CardRefusal.TooLong => TooLong,
            CardRefusal.Removed => Removed,
            _ => Refused,
        };
    }

    // The cards by topic
    public static class CardList
    {
        public const string Heading = "Karten";

        public const string Intro = "Hier stehen deine Karteikarten, nach Themen sortiert.";

        public const string OriginLabel = "Herkunft";

        public const string AllOrigins = "Alle Karten";

        public const string OnlyFromQuestions = "Aus Fragen gespeichert";

        public const string ShowCompleted = "Karten beendeter Lernziele anzeigen";

        public const string OnlyCompleted = "Zu deinen laufenden Lernzielen gibt es gerade keine Karten.";

        public const string OnlyCompletedHint = "Die Karten beendeter Lernziele sind noch da. Du kannst sie oben einblenden.";

        public const string OneCard = "1 Karte";

        public const string Cards = "{0} Karten";

        public const string SuspendedCount = "{0} ausgesetzt";

        public const string Active = "Aktiv";

        public const string Suspended = "Ausgesetzt";

        public const string Own = "Eigene Karte";

        public const string FromQuestion = "Aus einer Frage";

        public const string Changed = "Von dir geändert";

        public const string More = "Weitere Karten laden";

        public const string TopicHidden = "Dieses Thema ist ausgeblendet. Seine Karten pausieren, bis du es wieder einblendest.";

        public const string Link = "Karten ansehen";

        public const string Empty = "Du hast noch keine Karten.";

        public const string EmptyHint =
            "Karten entstehen aus deinem Material. Eine Frage, die diesmal nicht richtig war, kannst du nach der Antwort als Karte speichern.";

        public const string ToTopics = "Zu den Themen";

        // Cards are there, but their topics are gone
        public const string NoneInTopics = "Zu deinen Themen gibt es gerade keine Karten.";

        public const string GoalEmpty = "Zu diesem Lernziel gibt es noch keine Karten.";

        public const string GoalEmptyHint = "Füge Material hinzu oder wähl ein anderes Lernziel.";

        public const string AddMaterial = "Material hinzufügen";

        public const string NoneFromQuestions = "Hier gibt es keine Karten, die du aus Fragen gespeichert hast.";

        public const string ShowAll = "Alle Karten anzeigen";

        public const string TopicEmpty = "Zu „{0}“ gibt es noch keine Karten.";

        public const string TopicEmptyHint =
            "Lass dir Karten aus deinem Material erstellen. Eine Frage, die nicht richtig war, kannst du nach der Antwort als Karte speichern.";

        public const string LoadFailed = "Deine Karten ließen sich gerade nicht laden.";

        public const string TopicLoadFailed = "Die Karten zu diesem Thema ließen sich gerade nicht laden.";

        public static string Count(int cards, int suspended)
        {
            var count = cards == 1 ? OneCard : string.Format(CultureInfo.InvariantCulture, Cards, cards);
            return suspended == 0 ? count : $"{count}, {string.Format(CultureInfo.InvariantCulture, SuspendedCount, suspended)}";
        }
    }

    // #435: what the user can do with an open card
    public static class CardEditing
    {
        public const string Edit = "Bearbeiten";

        public const string EditCard = "Karte bearbeiten";

        public const string Suspend = "Aussetzen";

        public const string SuspendCard = "Karte aussetzen";

        public const string Resume = "Wieder aufnehmen";

        public const string ResumeCard = "Karte wieder aufnehmen";

        public const string Delete = "Löschen";

        public const string DeleteCard = "Karte löschen";

        public const string Front = "Frage";

        public const string Back = "Antwort";

        public const string Explanation = "Erklärung";

        public const string ExplanationHint = "Lässt du das Feld leer, verschwindet die Erklärung.";

        public const string StartsAnew =
            "Änderst du Frage oder Antwort, beginnt der Lernverlauf dieser Karte neu. Die Erklärung zählt nicht dazu.";

        public const string PairStays = "Die Gegenrichtung bleibt, wie sie ist.";

        public const string Save = "Speichern";

        public const string Saving = "Wird gespeichert …";

        public const string Cancel = "Abbrechen";

        public const string Saved = "Die Karte ist gespeichert.";

        public const string NotSaved = "Die Karte wurde nicht gespeichert.";

        public const string SuspendedNow = "Die Karte ist ausgesetzt. Sie kommt erst wieder dran, wenn du sie wieder aufnimmst.";

        public const string ResumedNow = "Die Karte ist wieder dabei.";

        public const string NotChanged = "Das hat nicht geklappt.";

        public const string AskDelete = "Diese Karte löschen?";

        public const string DeleteConsequence = "Ihr Lernverlauf geht mit. Das lässt sich nicht rückgängig machen.";

        public const string Deleting = "Wird gelöscht …";

        public const string Deleted = "Karte gelöscht.";

        public const string NotDeleted = "Die Karte ließ sich gerade nicht löschen.";
    }

    // #435: a card the user writes
    public static class NewCard
    {
        public const string Heading = "Neue Karte";

        public const string Topic = "Thema";

        public const string Both = "In beide Richtungen lernen";

        public const string BothHint = "Dann fragt dich eine zweite Karte nach der Frage. Die Antwort darf dafür höchstens 500 Zeichen lang sein.";

        public const string Create = "Karte anlegen";

        public const string OneSaved = "Die Karte ist gespeichert.";

        public const string BothSaved = "Beide Karten sind gespeichert.";

        // The answer got lost, a second try could make a second card
        public const string Unsure = "Wir wissen nicht, ob die Karte angelegt wurde. Sieh zuerst in deinen Karten nach.";

        public const string ToCards = "Zu den Karten";

        public const string NoTopic = "Eine Karte braucht ein Thema, und du hast noch keins.";

        public const string LoadFailed = "Deine Themen ließen sich gerade nicht laden.";
    }

    // #1218: the user's own cards whose topic was deleted
    public static class LooseCards
    {
        public const string Heading = "Karten ohne Thema";

        public const string Intro = "Diese Karten pausieren, bis du ihnen ein Thema gibst.";

        public const string Oldest = "Hier stehen die ältesten {0} von {1} Karten.";

        public const string TopicForAll = "Thema für alle Karten";

        public const string TopicForOne = "Thema für diese Karte";

        public const string AssignAll = "Alle {0} Karten zuordnen";

        public const string Assign = "Zuordnen";

        public const string Assigning = "Wird zugeordnet …";

        public const string ChooseTopic = "Wähl zuerst ein Thema.";

        public const string OneMoved = "1 Karte gehört jetzt zu „{0}“.";

        public const string Moved = "{0} Karten gehören jetzt zu „{1}“.";

        // Another tab was faster, or an earlier try got through after all
        public const string NothingLeft = "Alle Karten haben schon ein Thema.";

        public const string LoadFailed = "Die Karten ohne Thema ließen sich gerade nicht laden.";

        public const string NotThrough = "Das Zuordnen hat nicht geklappt.";

        public const string NothingChanged = "Es hat sich nichts geändert. Versuch es noch einmal.";

        public const string SafeToRepeat = "Versuch es noch einmal, dabei kann nichts doppelt passieren.";

        public const string TopicGone = "Dieses Thema gibt es nicht mehr. Wähl ein anderes.";

        public const string TopicHidden = "Dieses Thema ist ausgeblendet. Wähl ein anderes oder blende es zuerst ein.";

        public const string NoTopic = "Du hast noch kein Thema, dem du sie zuordnen kannst.";

        public static string MovedTo(int cards, string topic) => cards switch
        {
            0 => NothingLeft,
            1 => string.Format(CultureInfo.InvariantCulture, OneMoved, topic),
            _ => string.Format(CultureInfo.InvariantCulture, Moved, cards, topic),
        };
    }

    // Label, hint and source at every question and summary (#351).
    public static class Sources
    {
        public const string NoteLabel = "Hinweis zur KI";

        public const string AiGenerated = "KI-generiert";

        public const string AiFromDemo = "KI-generiert aus Demo-Material";

        public const string AiWithoutMaterial = "KI-generiert, ohne Quellmaterial";

        public const string MayErr = "KI kann Fehler machen.";

        public const string Heading = "Quelle";

        public const string HeadingMany = "Quellen";

        public const string Show = "Stelle ansehen";

        public const string Hide = "Stelle ausblenden";

        public const string Loading = "Quelle wird geladen …";

        public const string Gone = "Quelle nicht mehr vorhanden";

        public const string LoadFailed = "Die Quelle ließ sich gerade nicht laden.";

        public const string OpenOriginal = "Original öffnen";

        public const string Download = "Original herunterladen";

        public const string NewTab = "(öffnet in neuem Tab)";

        public const string Passage = "Textstelle";

        public const string CannotOpen = "Diese Quelle lässt sich hier nicht öffnen.";

        public const string Gap = "…";

        // A section of a pasted text, counted from 1. Numbers without the browser's culture (#1070).
        public static string Section(int position) => "Abschnitt " + Number(position + 1);

        public static string Pages(int from, int? to) =>
            to is { } last && last != from ? $"S. {Number(from)}–{Number(last)}" : $"S. {Number(from)}";

        private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // The summary of a topic (#346). Content's own sentences come as they are, these only fill in where it has none.
    // What an ended session brought (#406), shown by SessionResultView until #405 builds the screen around it.
    public static class SessionReport
    {
        public const string Evaluating = "Dein Lernstand wird berechnet …";

        public const string Ready = "Die Auswertung ist da.";

        public const string Slow = "Die Auswertung braucht gerade länger.";

        public const string SlowHint = "Was du gelernt hast, ist gespeichert und zählt. Schau gleich noch einmal nach.";

        public const string CheckAgain = "Noch einmal prüfen";

        public const string TopicRemoved = "Dieses Thema ist nicht mehr in deinem Lernziel.";

        public const string TopicRemovedHint = "Deine Antworten sind gezählt. Wie gut du das Thema kannst, zeigt Edvaniq dafür nicht mehr an.";

        public const string NotFound = "Diese Session gibt es nicht.";

        public const string Running = "Diese Session läuft noch.";

        public const string LoadFailed = "Das Ergebnis ließ sich nicht laden.";

        public const string MasteryLabel = "Wie gut du das Thema kannst";

        // #405: the main button after a session, the bonus one is Plan.StartBonus.
        public const string NextBlock = "Nächsten Block lernen";

        public const string GoalOpen = "Dein Tagesziel für heute ist noch offen.";

        public const string BonusOutsideGoal = "Die Bonus-Wiederholung zählt nicht zum Tagesziel.";

        public const string More = "mehr als vorher";

        public const string Less = "weniger als vorher";

        public const string Same = "so viel wie vorher";

        public const string StateLabel = "Stand";

        public const string CardsUnknown = "Wie viele Karten du gelernt hast, lässt sich gerade nicht abrufen. Deine Bewertungen sind gespeichert.";

        // "3 von 5 Fragen richtig, 2 diesmal nicht richtig", the second part only when there is one.
        public static string Counts(int correct, int answered, int wrong = 0) =>
            wrong > 0 ? $"{correct} von {answered} Fragen richtig, {wrong} diesmal nicht richtig" : $"{correct} von {answered} Fragen richtig";

        // Null without a card, there is nothing to say then
        public static string? Cards(int? learned) => learned switch
        {
            null => CardsUnknown,
            <= 0 => null,
            1 => LearnCards.OneLearned,
            { } count => string.Format(CultureInfo.InvariantCulture, LearnCards.Learned, count),
        };

        // A drop is said in words like a rise, never only by colour.
        public static string? Direction(int? before, int after) => before switch
        {
            null => null,
            { } start when after > start => More,
            { } start when after < start => Less,
            _ => Same,
        };

        // "Zellatmung: von 50 % auf 62 %, mehr als vorher. Stand: im Aufbau".
        public static string Topic(string name, int? before, int after, string? state)
        {
            var line = $"{name}: {Change(before, after)}";
            if (Direction(before, after) is { } direction)
            {
                line += $", {direction}";
            }

            return state is null ? line : $"{line}. {StateLabel}: {state}";
        }

        // Words, no arrow: screen readers skip it or read it as one.
        public static string Change(int? before, int after) => before is { } start ? $"von {start} % auf {after} %" : $"jetzt {after} %";
    }

    public static class Summary
    {
        public const string Link = "Zusammenfassung";

        public const string LengthLabel = "Länge";

        public const string Short = "Kurz";

        public const string Standard = "Standard";

        public const string Detailed = "Detailliert";

        public const string Loading = "Wird geladen …";

        public const string Writing = "Zusammenfassung wird erstellt …";

        public const string WritingHint = "Das dauert meist nicht länger als eine Minute.";

        public const string Ready = "Die Zusammenfassung ist da.";

        public const string Slow = "Die Zusammenfassung braucht gerade länger.";

        public const string SlowHint = "Sie wird weiter erstellt. Schau gleich noch einmal nach.";

        public const string CheckAgain = "Noch einmal prüfen";

        public const string Failed = "Die Zusammenfassung ließ sich nicht erstellen.";

        public const string FailedHint = "Versuch es noch einmal. Klappt es dann nicht, versuch es später.";

        public const string TryAgain = "Noch einmal";

        public const string Flagged = "Du hast diese Zusammenfassung gemeldet.";

        public const string FlaggedHint = "Wir prüfen sie. Bis dahin blenden wir sie aus.";

        public const string LoadFailed = "Die Zusammenfassung ließ sich gerade nicht laden.";

        public const string TopicGone = "Dieses Thema gibt es nicht oder nicht mehr.";

        public const string AddMaterial = "Material hinzufügen";

        public const string BackToTopics = "Zurück zu den Themen";
    }

    // #1419: the text the AI wrote for a topic without material
    public static class LearningText
    {
        public const string Link = "Lerntext lesen";

        public const string Heading = "Lerntext";

        // {0} is the topic.
        public const string HeadingOf = "Lerntext zu „{0}“";

        public const string Loading = "Lerntext wird geladen …";

        public const string Ready = "Der Lerntext ist da.";

        public const string NotReady = "Dieser Lerntext ist noch nicht fertig.";

        public const string Failed = "Der Lerntext ließ sich nicht erstellen.";

        public const string LoadFailed = "Der Lerntext ließ sich gerade nicht laden.";

        public const string None = "Zu diesem Thema gibt es gerade keinen Lerntext.";

        public const string NoneHint = "Lerntexte schreibt die KI nur, wenn du ohne eigenes Material lernst.";
    }

    // Cards the AI writes for a topic on request
    public static class CardRequest
    {
        public const string Button = "Karten erstellen";

        public const string MoreButton = "Weitere Karten erstellen";

        // For a screen reader, behind the button text
        public const string ForTopic = " zu „{0}“";

        public const string Writing = "Karten werden erstellt …";

        public const string WritingHint = "Das dauert meist nicht länger als eine Minute.";

        public const string Slow = "Das Erstellen dauert gerade länger.";

        public const string SlowHint = "Es läuft weiter. Schau gleich noch einmal nach.";

        public const string CheckAgain = "Noch einmal prüfen";

        public const string OneNew = "1 neue Karte ist da.";

        public const string SeveralNew = "{0} neue Karten sind da.";

        public const string Late = "Die Karten sind fertig und erscheinen gleich in deiner Kartenliste.";

        public const string NothingNew = "Aus deinem Material gibt es gerade keine neuen Karten.";

        public const string NothingNewHint = "Du kannst Material hinzufügen oder selbst eine Karte schreiben.";

        public const string Failed = "Die Karten ließen sich nicht erstellen.";

        public const string FailedHint = "Versuch es noch einmal. Klappt es dann nicht, versuch es später.";

        public const string MaterialChanged = "Das Material zu diesem Thema hat sich inzwischen geändert. Versuch es noch einmal.";

        public const string NotThrough = "Die Karten ließen sich gerade nicht erstellen.";

        public const string NotFollowed = "Gerade ist nicht zu sehen, ob die Karten fertig sind.";

        public const string TryAgain = "Noch einmal";

        public const string TopicGone = "Dieses Thema gibt es nicht oder nicht mehr.";

        public const string WithoutCards = "Themen ohne Karten";

        public const string WithoutCardsHint = "Die KI erstellt dir Karten aus deinem Material.";

        public const string TopicLabel = "Thema";

        public const string ChooseTopic = "Bitte wählen";
    }

    // What a card says besides its own text
    public static class Card
    {
        public const string Answer = "Antwort";

        public const string Explanation = "Erklärung";
    }

    // #475: reporting a question, a summary or a card
    public static class Report
    {
        public const string Open = "Melden";

        public const string OpenQuestion = "Frage melden";

        public const string OpenSummary = "Zusammenfassung melden";

        public const string OpenCard = "Karte melden";

        public const string AskQuestion = "Was stimmt mit dieser Frage nicht?";

        public const string AskSummary = "Was stimmt mit dieser Zusammenfassung nicht?";

        public const string AskCard = "Was stimmt mit dieser Karte nicht?";

        public const string Consequence = "Wir prüfen sie. Bis dahin blenden wir sie aus. Du kannst das nicht zurücknehmen.";

        public const string ConsequenceBoth =
            "Wir prüfen sie. Bis dahin blenden wir sie aus, auch die Gegenrichtung. Du kannst das nicht zurücknehmen.";

        public const string Wrong = "Inhalt stimmt nicht";

        public const string Inappropriate = "Inhalt ist unangemessen";

        public const string WithoutReason = "Ohne Grund melden";

        public const string Cancel = "Abbrechen";

        public const string Sending = "Wird gemeldet …";

        public const string NotThrough = "Deine Meldung ist nicht angekommen.";

        public const string NotThroughHint = "Versuch es noch einmal, dabei kann nichts doppelt passieren.";

        public const string QuestionDone = "Du hast diese Frage gemeldet.";

        public const string QuestionDoneHint = "Wir prüfen sie. Bis dahin blenden wir sie aus. Für deinen Lernstand zählt sie nicht.";

        public const string QuestionGone = "Diese Frage gibt es nicht mehr.";

        public const string SummaryGone = "Diese Zusammenfassung gibt es nicht mehr.";

        public const string CardDone = "Du hast diese Karte gemeldet.";

        public const string CardDoneHint = "Wir prüfen sie. Bis dahin blenden wir sie aus. Für deinen Lernstand zählt sie nicht.";

        public const string CardGone = "Diese Karte gibt es nicht mehr.";

        public const string QuizEmpty = "In diesem Quiz ist keine Frage mehr übrig.";

        public const string QuizEmptyHint = "Du hast die offenen Fragen gemeldet. Es geht trotzdem weiter.";

        public const string ChecksEmpty = "Es ist keine Checkfrage mehr übrig.";

        public const string NoFurtherQuestions = "Zu diesem Thema gibt es gerade keine weiteren Fragen.";

        public const string NoFurtherQuestionsHint = "Wähl ein anderes Thema oder lies die Zusammenfassung.";
    }

    // #443: learning the cards that are due
    public static class LearnCards
    {
        public const string Heading = "Karten lernen";

        public const string HeadingOf = "Karten zu „{0}“";

        public const string Loading = "Karten werden geladen …";

        // Only for a screen reader
        public const string Ready = "Deine Karten sind da.";

        public const string LoadFailed = "Die Karten ließen sich gerade nicht laden.";

        public const string OneLeft = "Noch 1 Karte";

        public const string Left = "Noch {0} Karten";

        public const string Front = "Frage";

        public const string Reveal = "Antwort zeigen";

        public const string Rate = "Wie gut wusstest du es?";

        public const string Again = "Nochmal";

        public const string Hard = "Schwer";

        public const string Good = "Gut";

        public const string Easy = "Leicht";

        public const string Saving = "Wird gespeichert …";

        public const string NotSaved = "Deine Bewertung ist nicht angekommen.";

        public const string NotSavedHint = "Wähl noch einmal, sie zählt nur einmal.";

        public const string NextCard = "Nächste Karte";

        public const string RoundDone = "Runde geschafft.";

        public const string OneLearned = "Du hast 1 Karte gelernt.";

        public const string Learned = "Du hast {0} Karten gelernt.";

        public const string NoneLeft = "Keine Karte mehr übrig.";

        public const string GoOn = "Weiter";

        public const string TopicEmpty = "Zu diesem Thema gibt es noch keine Karten.";

        public const string Practice = "Üben";

        public const string AllDone = "Alles erledigt.";

        public const string AllDoneHint = "Gerade ist keine Karte fällig. Mach mit deinem Tagesplan weiter.";

        public const string Enough = "Für heute genug.";

        public const string EnoughHint = "Die übrigen Karten bleiben fällig und kommen wieder. Wenn du magst, lern jetzt schon weiter.";

        public const string KeepLearning = "Weiterlernen";

        // #445: the limit of new cards a day
        public const string OnlyNewHint =
            "Du hast die neuen Karten für heute geschafft. In kleinen Portionen bleiben sie besser im Kopf, morgen kommen wieder neue dazu.";

        public const string ToPlan = "Zum Tagesplan";
    }

    // #459: the review at the start of a session, cards first, then questions
    public static class Review
    {
        public const string LoadingQuestions = "Fragen werden geladen …";

        public const string QuestionsFailed = "Die Fragen ließen sich gerade nicht laden.";

        public const string CardsStayDue = "Du kannst auch ohne Karten weitermachen. Sie bleiben fällig und kommen wieder.";

        public const string QuestionsLater = "Du kannst auch ohne diese Fragen weitermachen.";

        public const string WithoutCards = "Ohne Karten weiter";

        public const string WithoutQuestions = "Ohne Fragen weiter";

        // Planning got no answer when it put the review together
        public const string CardsMissing = "Deine Karten sind gerade nicht erreichbar.";

        public const string CardsMissingHint = "Es geht ohne sie weiter. Sie bleiben fällig und kommen wieder.";

        public const string QuestionsMissing = "Ein Teil deiner Fragen ist gerade nicht erreichbar.";

        public const string BothMissing = "Deine Karten und ein Teil deiner Fragen sind gerade nicht erreichbar.";

        public const string MissingHint = "Es geht ohne sie weiter. Sie kommen ein anderes Mal.";

        public const string NotYet = "Das hat gerade noch nicht geklappt.";

        public const string Done = "Wiederholung geschafft.";
    }

    // Hints on the practice page around the question.
    public static class Quiz
    {
        public const string Loading = "Wird geladen …";

        // Only for a screen reader
        public const string Ready = "Die Frage ist da.";

        public const string NoQuestions = "Zu diesem Thema gibt es noch keine Fragen.";

        public const string NoQuestionsHint =
            "Sie entstehen nach dem Einfügen im Hintergrund und brauchen meist ein paar Minuten. Versuch es gleich noch einmal oder wähl ein anderes Thema.";

        // A topic the user made themselves (#317): questions only come from material, so nothing is promised (#388).
        public const string NoQuestionsOwnTopic = "Zu diesem Thema gibt es keine Fragen.";

        public const string NoQuestionsOwnTopicHint =
            "Fragen entstehen aus deinem Material. Zu einem Thema, das du selbst angelegt hast, gibt es noch keins. Wähl ein anderes Thema.";

        // The way to the summary while there are no questions, or while they come again (#388).
        public const string ReadSummary = "Zusammenfassung lesen";

        // All questions of the topic were answered lately, so they come a second time (#387, #388).
        public const string Repeated = "Du hast alle Fragen zu diesem Thema in letzter Zeit beantwortet.";

        public const string RepeatedHint =
            "Die Fragen kommen jetzt ein zweites Mal. Lies die Zusammenfassung oder wähl ein anderes Thema, wenn du Abwechslung willst.";

        public const string TopicGone = "Dieses Thema gibt es nicht oder nicht mehr.";

        public const string LoadFailed = "Die Frage ließ sich gerade nicht laden.";

        public const string NotThrough = "Deine Antwort ist nicht angekommen.";

        public const string NotThroughHint = "Schickst du sie noch einmal, zählt sie trotzdem nur einmal.";

        public const string NothingChosen = "Wähl zuerst eine Antwort aus.";

        // Under a multiple choice question (#357), read out with it.
        public const string SeveralRight = "Mehrere Antworten können richtig sein.";

        // A kind of question this version of the app can't show, so it doesn't pretend to.
        public const string UnknownType = "Diese Frage kann die App noch nicht anzeigen.";

        public const string UnknownTypeHint = "Mit der nächsten Frage geht es weiter.";

        // At each option of a graded multiple choice question, in words next to the symbol.
        public const string RightChosen = "Richtig gewählt";

        public const string WrongChosen = "Gewählt, aber nicht richtig";

        public const string RightMissed = "Richtig, aber nicht gewählt";

        public const string AskAgain = "Noch einmal versuchen";

        public const string OtherTopic = "Anderes Thema wählen";

        public const string BackToTopics = "Zurück zu den Themen";
    }

    // The quiz of a block, question after question (#357). {0} and {1} are numbers.
    public static class BlockQuiz
    {
        public const string Progress = "Frage {0} von {1}";

        public const string Next = "Nächste Frage";

        public const string Skip = "Weiter";

        public const string ToResult = "Zum Ergebnis";

        public const string LoadFailed = "Das Quiz ließ sich gerade nicht laden.";

        // The topic had too few questions for the quiz (#387, #388).
        public const string PoolTooSmall = "Zu diesem Thema gibt es erst wenige Fragen.";

        public const string PoolTooSmallHint = "Einzelne Fragen kommen deshalb doppelt, oder das Quiz ist kürzer.";

        public const string Done = "Quiz geschafft.";

        public const string Tally = "{0} von {1} Fragen richtig.";

        public const string DoneHint = "Mit den Erklärungen von heute fällt es dir beim nächsten Mal leichter.";
    }

    // The learning unit for a new topic (#358): summary, check questions, result.
    public static class NewTopicUnit
    {
        public const string Step = "Schritt {0} von 3: {1}";

        public const string SummaryStep = "Zusammenfassung";

        public const string ChecksStep = "Checkfragen";

        public const string DoneStep = "Ergebnis";

        public const string ToChecks = "Weiter zu den Checkfragen";

        public const string LoadingChecks = "Checkfragen werden geladen …";

        public const string ChecksFailed = "Die Checkfragen ließen sich gerade nicht laden.";

        public const string NoChecks = "Für dieses Thema gibt es noch keine Checkfragen.";

        public const string NoChecksHint = "Du kannst die Einheit mit der Zusammenfassung abschließen.";

        public const string Finish = "Einheit abschließen";

        public const string Done = "Einheit geschafft.";

        public const string SummaryRead = "Zusammenfassung gelesen.";

        public const string SummaryMissing = "Die Zusammenfassung war diesmal nicht verfügbar.";

        public const string Tally = "{0} von {1} Checkfragen richtig.";

        public const string NoTally = "Checkfragen gibt es für dieses Thema noch nicht.";

        public const string DoneHint = "Damit hast du einen guten Einstieg in das Thema. Die nächsten Einheiten bauen darauf auf.";
    }

    // #396: a block's learning session, not the login one above. {0} and {1} are numbers, {2} the step
    public static class Runner
    {
        public const string Title = "Lernsession";

        // The link at each open block of the plan, {0} the topic's name for a screen reader.
        public const string Learn = "Lernen";

        public const string LearnTopic = "zu „{0}“";

        public const string StepsLabel = "Ablauf der Session";

        public const string Step = "Schritt {0} von {1}: {2}";

        public const string ReviewStep = "Wiederholung";

        public const string IntroductionStep = "Neues Thema";

        public const string QuizStep = "Quiz";

        public const string OtherStep = "Weiterer Schritt";

        public const string DoneStep = "Abschluss";

        public const string Starting = "Die Session wird gestartet …";

        public const string Saving = "Wird gespeichert …";

        public const string ToQuiz = "Weiter zum Quiz";

        public const string ToNext = "Weiter";

        public const string Complete = "Session abschließen";

        // A step this app version can't show yet
        public const string UnknownStep = "Diesen Schritt kann die App noch nicht anzeigen.";

        public const string UnknownStepHint = "Mit dem nächsten Schritt geht es weiter.";

        public const string Abort = "Abbrechen";

        public const string AbortQuestion = "Session jetzt abbrechen?";

        public const string AbortHint = "Deine Antworten bis hierhin zählen. Der Block bleibt offen, du kannst ihn später weiterlernen.";

        // #402: also below the title once it's broken off, a bonus review never goes on with its rest
        public const string BonusAbortHint = "Deine Antworten bis hierhin zählen. Eine neue Bonus-Wiederholung kannst du später starten.";

        public const string AbortConfirm = "Ja, abbrechen";

        public const string KeepLearning = "Weiterlernen";

        public const string Completed = "Session abgeschlossen.";

        public const string CompletedHint = "Deine Antworten sind gespeichert. Hier siehst du, was die Session gebracht hat.";

        public const string BlockGone = "Diesen Block gibt es im Plan nicht mehr.";

        public const string BlockGoneHint = "Dein Plan hat sich inzwischen geändert. Auf der Startseite siehst du ihn, wie er jetzt ist.";

        public const string BlockDone = "Dieser Block ist schon erledigt.";

        public const string BlockDoneHint = "Auf der Startseite wartet der nächste offene Block.";

        public const string Ended = "Diese Session ist schon beendet.";

        public const string EndedHint = "Deine Antworten bis dahin zählen. Auf der Startseite geht es weiter.";

        // #409: the bonus review needs a topic that was learned already.
        public const string BonusTitle = "Bonus-Wiederholung";

        public const string NoBonusTopic = "Für eine Bonus-Wiederholung gibt es gerade kein passendes Thema.";

        public const string NoBonusTopicHint = "Sobald du ein Thema aus deinem Plan gelernt hast, kannst du es hier wiederholen.";

        public const string StartFailed = "Die Session ließ sich gerade nicht starten.";

        public const string StepFailed = "Der nächste Schritt ließ sich gerade nicht laden.";

        // #397: after a while without connection only the button is left
        public const string StoppedAsking = "Die Seite fragt jetzt nicht mehr von selbst nach. Mit „" + Connection.Retry + "“ geht es noch einmal.";

        // #397: Planning keeps one session per user, on whichever device it was started
        public const string OtherSession = "Du hast schon eine Session offen, vielleicht auf einem anderen Gerät. Hier geht es mit ihr weiter.";

        public const string MovedOn = "Auf einem anderen Gerät ging es inzwischen weiter.";

        public const string EndedElsewhere = "Vielleicht wurde sie auf einem anderen Gerät beendet.";

        public const string CompleteFailed = "Die Session ließ sich gerade nicht abschließen.";

        public const string AbortFailed = "Die Session ließ sich gerade nicht abbrechen.";

        // #402, #523: on Home, sent there because the session's topic or goal is gone or completed
        public const string EndedFromOutside = "Deine Session ist beendet.";

        public const string TopicGoneHint = "Zu diesem Thema wurde etwas gelöscht, deshalb ging es dort nicht weiter. Hier siehst du deinen aktuellen Plan.";

        public const string GoalDeletedHint = "Das Lernziel dazu gibt es nicht mehr, deshalb ging es dort nicht weiter. Hier siehst du deinen aktuellen Plan.";

        public const string GoalCompletedHint = "Du hast das Lernziel dazu beendet. Was du beantwortet hast, zählt. Hier siehst du deinen aktuellen Plan.";

        public const string ToHome = "Zur Startseite";

        public static string StepOf(int number, int count, string name) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, Step, number, count, name);

        public static string LearnTopicOf(string name) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, LearnTopic, name);
    }

    // #1286: next to refused material, contacts checked at the source on 2026-12-26
    public static class Help
    {
        public const string Heading = "Falls du mal reden möchtest";

        public const string Intro = "Die „Nummer gegen Kummer“ ist für alle Kinder und Jugendlichen da, egal, worum es geht. Das ist kostenlos und anonym.";

        public const string Why = "Dieser Hinweis steht bei jeder Ablehnung aus diesem Grund.";

        public static HelpWay Emergency { get; } = new("Bei akuter Lebensgefahr ruf sofort die ", "112", "tel:112", " an.");

        public static IReadOnlyList<HelpWay> Ways { get; } =
        [
            new("Anrufen: ", "116 111", "tel:116111", ", montags bis samstags von 14 bis 20 Uhr"),
            new("Schreiben: jederzeit per Mail über ", "nummergegenkummer.de (öffnet eine neue Seite)", "https://www.nummergegenkummer.de/kinder-und-jugendberatung/"),
            new("Tag und Nacht: TelefonSeelsorge, ", "0800 1110111", "tel:08001110111"),
        ];
    }

    // The newest text and the topics on the topics page.
    public static class Material
    {
        public const string PageHeading = "Themen";

        public const string PasteHint = "Ein Skript oder eine Mitschrift, aus der du lernen willst. Edvaniq erkennt daraus die Themen.";

        public const string LoadFailed = "Der Stand ließ sich gerade nicht laden.";

        // Under the text field (#312): the text goes to an AI.
        public const string NoPersonalData =
            "Gib keine persönlichen Daten ein, etwa Namen, Adressen oder Telefonnummern. Eine KI wertet den Text aus.";

        // #532: the goal the page shows, new material goes there.
        public const string GoalLabel = "Lernziel";

        public const string GoalHint = "Neues Material kommt zu diesem Lernziel.";

        public const string GoalEmpty = "Zu diesem Lernziel gibt es noch kein Material.";

        public const string GoalEmptyHint = "Füge einen Text ein oder lade eine Datei hoch, dann erscheinen hier deine Themen.";

        public const string ToPaste = "Text einfügen";

        public const string ToUpload = "Datei hochladen";

        public const string Add = "Material hinzufügen";

        // The way into the directory, where topics can be changed.
        public const string EditTopics = "Themen bearbeiten";

        public const string KindLabel = "Was möchtest du hinzufügen?";

        // The form is folded up and still holds something.
        public const string DraftKept = "Dein angefangener Text ist noch da.";

        public const string WithoutGoal = "Ohne Lernziel";

        public const string KeepWaiting = "Weiter warten";

        public const string TextNotThrough =
            "Der Text ist nicht angekommen. Edvaniq ist gerade nicht erreichbar. Versuch es in ein paar Sekunden noch einmal.";

        // {0} is the title of the newest text, placed by the view.
        public const string Analyzing = "„{0}“ wird analysiert …";

        public const string AnalyzingHint = "Das kann ein paar Minuten dauern. Die Themen erscheinen hier von selbst.";

        // #555: the second step of an analysis
        public const string QuestionsHint = "Die Themen sind erkannt. Jetzt entstehen die Fragen dazu.";

        public const string AiDown = "Die KI ist gerade nicht verfügbar.";

        public const string AiDownHint = "Edvaniq versucht es in ein paar Minuten von selbst noch einmal. Du kannst die Seite verlassen.";

        public static string Progress(int ready, int failed, int all) =>
            failed == 0 ? $"{ready} von {all} fertig" : $"{ready} von {all} fertig, {failed} fehlgeschlagen";

        public const string AnalysisSlow = "Die Analyse von „{0}“ dauert länger als gedacht.";

        public const string AnalysisSlowHint = "Du kannst weiter warten oder später wiederkommen.";

        public const string AnalysisFailed = "Die Analyse von „{0}“ hat nicht geklappt.";

        // When Content names no reason.
        public const string AnalysisFailedHint = "Versuch es noch einmal.";

        public const string Ready = "Die Themen aus „{0}“ sind da.";

        // The review after an analysis (#295).
        public const string Review =
            "Prüf kurz, ob sie passen. Du kannst sie umbenennen, ausblenden und ergänzen oder gleich üben.";

        public const string ReviewLink = "Themen prüfen";

        public const string ReviewSkip = "Überspringen";

        public const string ReviewSkipped = "Prüfen kannst du sie jederzeit später über „Themen bearbeiten“.";

        public static string WithTitle(string text, string title) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, text, title);
    }

    // When the login ran out or ended elsewhere. What was not sent yet stays (Shell/Drafts).
    // #285: the list of every document on the topics page
    public static class MaterialList
    {
        public const string Heading = "Dein Material";

        public static string HeadingWith(int count) => $"{Heading} ({count})";

        public static string KindOf(DocumentSource source, string? format) => (source, format) switch
        {
            (DocumentSource.Text, null) => "Eingefügter Text",
            (_, DocumentFormats.Pdf) => "PDF",
            (_, DocumentFormats.Docx) => "Word-Dokument",
            (_, DocumentFormats.Text) => "Textdatei",
            (_, DocumentFormats.Markdown) => "Markdown-Datei",
            _ => "Datei",
        };

        public static string StatusOf(DocumentInfo document) => document switch
        {
            { Status: DocumentStatus.Ready } => "Bereit",
            { Status: DocumentStatus.Failed } => "Fehlgeschlagen",
            { WaitsForAi: true } => "Wartet auf die KI",
            { Status: DocumentStatus.Uploaded } => "Wartet auf die Analyse",
            { Step: DocumentSteps.Topics } => "Themen werden erkannt",
            { Step: DocumentSteps.Questions } => "Fragen werden erstellt",
            _ => "Wird analysiert",
        };

        public const string Delete = "Löschen";

        public static string DeleteQuestion(string title) => $"„{title}“ löschen?";

        public const string WhatGoes = "Das wird mit gelöscht:";

        public static readonly IReadOnlyList<string> Goes =
        [
            "Themen, zu denen du kein anderes Material hast",
            "die Fragen und Karteikarten aus diesem Material",
            "Zusammenfassungen, die dieses Material nutzen",
        ];

        public const string Progress =
            "Bleibt ein Thema, bleibt auch dein Lernstand dazu. Fällt ein Thema weg, ist auch dein Lernstand dazu verloren. " +
            "Fügst du das Material später wieder hinzu, fängst du dort von vorn an.";

        public const string NoWayBack = "Das Löschen lässt sich nicht rückgängig machen.";

        public static string OwnCards(int count) => count == 1
            ? "Zu den Themen, die wegfallen, gibt es eine Karte von dir. Was soll mit ihr passieren?"
            : $"Zu den Themen, die wegfallen, gibt es {count} Karten von dir. Was soll mit ihnen passieren?";

        public const string OwnCardsHint =
            "Behaltene Karten pausieren, bis du sie einem anderen Thema zuordnest. Dein Lernverlauf dazu bleibt. Beim Mitlöschen geht er verloren.";

        public const string KeepOwnCards = "Behalten";

        public const string DeleteOwnCards = "Mitlöschen";

        public const string LookingForOwnCards = "Wir schauen nach, ob Karten von dir betroffen sind …";

        public const string OwnCardsStay = "Deine Karten bleiben.";

        public const string OwnCardsGo = "Deine Karten werden mitgelöscht.";

        public const string ConfirmDelete = "Endgültig löschen";

        public const string Deleting = "Wird gelöscht …";

        public const string Cancel = "Abbrechen";

        public static string Deleted(string title) => $"„{title}“ ist gelöscht. Deine Themen werden gleich aktualisiert.";

        public static string StillThere(string title) => $"„{title}“ ist noch da. Das Löschen hat nicht geklappt.";

        public const string DeleteUnclear =
            "Wir haben keine Antwort bekommen. Vielleicht ist das Material schon gelöscht. Versuch es noch einmal, dabei kann nichts doppelt passieren.";
    }

    public static class Session
    {
        public const string Ended = "Deine Anmeldung ist abgelaufen.";

        public const string EndedHint = "Melde dich neu an, dann geht es hier weiter. Was du noch nicht gesendet hast, bleibt erhalten.";

        public const string SignInAgain = "Neu anmelden";

        public const string OnLogin = "Nach dem Anmelden geht es dort weiter, wo du warst.";

        public const string TextKept = "Dein Text ist noch nicht angekommen. Er bleibt hier, bis du dich neu angemeldet hast.";

        public const string TextBack = "Dein Text von vorhin ist noch da. Schick ihn ab, wenn er fertig ist.";

        public const string AnswerKept = "Deine Antwort ist noch nicht angekommen. Nach dem Anmelden kannst du sie hier noch einmal prüfen, sie zählt einmal.";

        public const string AnswerBack = "Deine Frage von vorhin ist noch offen. Prüf deine Antwort, sie zählt einmal.";
    }

    // Login page hints, only the fallback where the host sends a sentence.
    // One hint for a wrong address, name or password: nobody learns whether an account exists.
    public static class Login
    {
        // In front of the name in the menu, only for screen readers.
        public const string SignedInAs = "Angemeldet als";

        public const string Missing = "Gib deine E-Mail-Adresse oder deinen Namen und dein Passwort ein.";

        public const string WrongCredentials = "E-Mail, Name oder Passwort stimmen nicht. Prüf alles und versuch es noch einmal.";

        public const string TooManyAttempts = "Zu viele Anmeldeversuche. Versuch es später noch einmal.";

        // Same words for an unknown name, and no wait: both would tell too much.
        public const string Locked = "Die Anmeldung ist nach zu vielen Fehlversuchen vorübergehend gesperrt. Versuch es später noch einmal.";

        public const string Unavailable = "Die Anmeldung ist gerade nicht möglich. Versuch es in ein paar Minuten noch einmal.";

        public const string Unconfirmed = "Bestätige zuerst deine E-Mail-Adresse mit dem Link aus unserer Mail.";

        public const string Resend = "Link neu senden";

        public const string Resending = "Link wird gesendet …";

        // Fallback for the host's sentence, never says whether the address has an account.
        public const string Resent = "Wenn zu dieser Adresse ein Konto auf seine Bestätigung wartet, ist ein neuer Link unterwegs. Schau in dein Postfach, auch in den Spam-Ordner.";

        public const string MailDelayed = "Die Mail kann sich verspäten.";

        public const string ResendLimited = "Gerade geht das nicht noch einmal. Versuch es später noch einmal.";

        public const string ResendUnavailable = "Der Link lässt sich gerade nicht senden. Versuch es in ein paar Minuten noch einmal.";

        public const string AwaitingApprovalTitle = "Fast geschafft";

        // Minor waiting for approval, only after the right password. Has to make sense to a child.
        public const string AwaitingApproval = "Dein Konto ist angelegt, aber noch nicht freigeschaltet. Weil du noch nicht 18 bist, brauchen wir vorher die Erlaubnis deiner Eltern. Sobald sie da ist, schalten wir dein Konto frei, und du kannst dich hier anmelden.";

        public const string NoAccount = "Noch kein Konto?";

        public const string ToRegistration = "Registrieren";
    }

    // #494: the public start page, it promises only what the app can do today
    public static class Start
    {
        public const string Heading = "Lernen mit deinem eigenen Material";

        public const string Intro = "Edvaniq macht aus deinen Unterlagen Themen und Übungsfragen und plant, was du heute lernst.";

        public const string StepsHeading = "So funktioniert es";

        public const string StepMaterial = "Füge einen Text ein oder lade eine Datei hoch.";

        public const string StepTopics = "Eine KI erkennt darin die Themen und schreibt Fragen dazu.";

        public const string StepPlan = "Dein Tagesplan zeigt dir, was heute dran ist.";

        public const string StepProgress = "Du beantwortest Fragen und siehst, wie gut du jedes Thema schon kannst.";

        public const string CheckAi = "Vergleiche die Inhalte im Zweifel mit deinen Unterlagen.";

        public const string FaqHeading = "Häufige Fragen";

        public const string FaqClose = "Schließen";

        public const string FaqAi = "Stimmt alles, was die KI schreibt?";

        public const string FaqAiReport = "Stimmt eine Frage oder eine Zusammenfassung nicht, kannst du sie melden.";

        public const string FaqData = "Was passiert mit meinen Daten?";

        public const string FaqDataAnswer = "Edvaniq speichert dein Material und deine Antworten in deinem Konto. Den Text aus deinem Material wertet ein externer KI-Dienst aus. Werbung und Tracker gibt es nicht. Dein Konto kannst du in den Einstellungen selbst löschen.";

        public const string FaqDataLink = "Zum Datenschutzhinweis";

        public const string FaqMaterial = "Welches Material kann ich nutzen?";

        public const string FaqMaterialAnswer = "Du kannst Text einfügen oder eine Datei mit .pdf, .docx, .txt oder .md hochladen. Nimm nur Material, das von dir ist oder das du nutzen darfst, und keins mit Daten anderer Personen. Du kannst es später wieder löschen.";

        public const string FaqContact = "Wie erreiche ich euch?";

        // #496 brings the address for this answer
        public const string FaqContactAnswer = "Die Kontaktdaten stehen im Impressum.";

        public const string FaqContactLink = "Zum Impressum";

        public const string Invite = "Edvaniq ist in einer Testphase. Für ein neues Konto brauchst du einen Einladungscode.";

        public const string Minors = "Bist du unter 18, brauchst du außerdem die Erlaubnis deiner Eltern.";

        public const string ToLogin = "Anmelden";
    }

    // Registration with an invite code. Identity owns the rules, the page checks what is missing.
    public static class Registration
    {
        public const string Heading = "Registrieren";

        public const string EmailLabel = "E-Mail-Adresse";

        public const string PasswordLabel = "Passwort";

        public const string InviteLabel = "Einladungscode";

        public const string PseudonymLabel = "Spitzname";

        public const string PseudonymHint = "So siehst du dich in Edvaniq. Ein echter Name ist nicht nötig.";

        public const string BirthYearLabel = "Geburtsjahr";

        public const string BirthYearHint = "Nur das Jahr, zum Beispiel 2010.";

        public const string ConsentStart = "Ich stimme den ";

        public const string TermsLink = "Nutzungsbedingungen";

        public const string ConsentMiddle = " und dem ";

        public const string PrivacyLink = "Datenschutzhinweis";

        public const string ConsentEnd = " zu.";

        public const string NewTab = " (öffnet in einem neuen Tab)";

        public const string EmailMissing = "Gib deine E-Mail-Adresse ein.";

        public const string PasswordMissing = "Gib ein Passwort ein.";

        public const string InviteMissing = "Gib deinen Einladungscode ein.";

        public const string PseudonymMissing = "Gib einen Spitznamen ein.";

        public const string BirthYearMissing = "Gib dein Geburtsjahr als Zahl ein, zum Beispiel 2010.";

        public const string ConsentMissing = "Stimm den Nutzungsbedingungen und dem Datenschutzhinweis zu.";

        public const string FixFields = "Bitte prüf die markierten Felder.";

        public const string Submit = "Konto anlegen";

        public const string Submitting = "Konto wird angelegt …";

        public const string Limited = "Gerade geht das von hier nicht. Versuch es später noch einmal.";

        public const string Failed = "Das hat gerade nicht geklappt. Versuch es in ein paar Minuten noch einmal.";

        public const string TextsUnavailable = "Die Nutzungsbedingungen lassen sich gerade nicht laden. Lad die Seite in ein paar Minuten neu.";

        public const string SentTitle = "Fast geschafft";

        // Fallback for the host's sentence, the same whether the address has an account or not.
        public const string Sent = "Schau in dein Postfach: Dort wartet eine Mail mit dem nächsten Schritt. Schau auch im Spam-Ordner nach.";

        // Everyone sees it: the age rule stays with Identity.
        public const string Minors = "Bist du unter 18, braucht dein Konto nach der Bestätigung noch die Erlaubnis deiner Eltern. Sobald sie da ist, schalten wir es frei.";

        public const string ToLogin = "Zur Anmeldung";

        public const string HaveAccount = "Schon ein Konto?";
    }

    // Page behind the confirmation mail link. A refused link never tells whether an account exists.
    public static class Confirmation
    {
        public const string Heading = "Adresse bestätigen";

        public const string Confirming = "Deine Adresse wird bestätigt …";

        public const string Confirmed = "Deine Adresse ist bestätigt. Du kannst dich jetzt anmelden.";

        public const string Minors = "Bist du unter 18, wartet dein Konto noch auf die Erlaubnis deiner Eltern. Sobald sie da ist, schalten wir es frei.";

        public const string Expired = "Dieser Link ist abgelaufen. Fordere unten einen neuen an.";

        public const string Used = "Dieser Link wurde schon benutzt oder durch einen neueren ersetzt.";

        public const string Invalid = "Dieser Link stimmt nicht. Kopier ihn vollständig aus der Mail oder fordere unten einen neuen an.";

        public const string Limited = "Gerade geht das von hier nicht. Versuch es später noch einmal.";

        public const string Unavailable = "Die Bestätigung hat gerade nicht geklappt. Versuch es in ein paar Minuten noch einmal.";

        public const string Retry = "Noch einmal versuchen";

        public const string NewLinkHeading = "Neuen Link anfordern";

        public const string EmailLabel = "E-Mail-Adresse";

        public const string EmailMissing = "Gib deine E-Mail-Adresse ein.";
    }

    // Forgotten password: no hint whether an account exists, no automatic login afterwards.
    public static class Reset
    {
        public const string ForgotLink = "Passwort vergessen?";

        public const string RequestHeading = "Passwort vergessen";

        public const string RequestIntro = "Gib die E-Mail-Adresse deines Kontos ein. Wir schicken dir einen Link, mit dem du ein neues Passwort festlegst.";

        public const string EmailLabel = "E-Mail-Adresse";

        public const string EmailMissing = "Gib deine E-Mail-Adresse ein.";

        public const string Request = "Link anfordern";

        public const string Requesting = "Link wird angefordert …";

        // Fallback for the host's sentence, the same for every address.
        public const string Requested = "Wenn es zu dieser Adresse ein Konto gibt, ist ein Link unterwegs. Schau in dein Postfach, auch in den Spam-Ordner.";

        public const string RequestLimited = "Gerade geht das nicht noch einmal. Versuch es später noch einmal.";

        public const string RequestUnavailable = "Das hat gerade nicht geklappt. Versuch es in ein paar Minuten noch einmal.";

        public const string NewHeading = "Neues Passwort festlegen";

        public const string NewLabel = "Neues Passwort";

        public const string RepeatLabel = "Neues Passwort wiederholen";

        public const string NewMissing = "Gib ein neues Passwort ein.";

        public const string Mismatch = "Die beiden Passwörter sind nicht gleich.";

        public const string Save = "Passwort speichern";

        public const string Saving = "Passwort wird gespeichert …";

        public const string Done = "Dein neues Passwort gilt. Melde dich damit an.";

        public const string PasswordRules = "Dieses Passwort passt nicht zu den Regeln.";

        public const string Expired = "Dieser Link ist abgelaufen.";

        public const string Used = "Dieser Link wurde schon benutzt oder durch einen neueren ersetzt.";

        public const string Invalid = "Dieser Link stimmt nicht. Kopier ihn vollständig aus der Mail oder fordere einen neuen an.";

        public const string NewLink = "Neuen Link anfordern";

        public const string Limited = "Gerade geht das von hier nicht. Versuch es später noch einmal.";

        public const string Unavailable = "Das Passwort ließ sich gerade nicht speichern. Versuch es in ein paar Minuten noch einmal.";
    }

    // The mastery after an answer, which comes a moment later (#222).
    public static class Progress
    {
        public const string Heading = "Dein Lernstand";

        public const string Updating = "Dein Lernstand wird aktualisiert …";

        public const string Late = "Dein Lernstand ist noch nicht aktualisiert.";

        public const string LateHint = "Deine Antwort ist gespeichert und zählt. Prüf es gleich noch einmal.";

        public const string Check = "Erneut prüfen";

        public const string New = "neu";

        public const string Weakness = "Schwäche";

        public const string Building = "im Aufbau";

        public const string Secure = "sicher";

        public const string Loading = "Dein Lernstand wird geladen …";

        public const string LoadFailed = "Dein Lernstand ließ sich gerade nicht laden.";

        public const string TopicsStillThere = "Deine Themen kannst du trotzdem ansehen und bearbeiten.";

        // Null for a state this client doesn't know yet.
        public static string? StateOf(TopicState? state) => state switch
        {
            TopicState.New => New,
            TopicState.Weakness => Weakness,
            TopicState.Building => Building,
            TopicState.Secure => Secure,
            _ => null,
        };
    }

    // The due cards on Home (#460).
    public static class DueCards
    {
        public const string Heading = "Fällige Karten";

        public const string One = "1 Karte für heute";

        public const string Several = "{0} Karten für heute";

        // {0} is today's round, {1} everything that is due.
        public const string SomeOfThem = "{0} von {1} für heute";

        public const string EnoughHint = "Die übrigen Karten bleiben fällig und kommen wieder.";

        public const string NothingDue = "Gerade ist keine Karte fällig.";

        public const string NoCardsHint = "Karten entstehen aus deinem Material.";

        public const string ToCards = "Karten ansehen";

        // Below the heading, there is one line for it.
        public const string LoadFailed = "Nicht geladen.";

        public const string Limited = "Warte einen Moment.";

        public const string Details = "Details";
    }

    // The weaknesses on Home (#454).
    public static class Weaknesses
    {
        public const string Heading = "Deine Schwächen";

        public const string Intro = "Bei diesen Themen bringt dir Üben gerade am meisten.";

        public const string NotYet = "Nach ein paar Fragen siehst du hier, was noch Übung braucht.";

        public const string None = "Gerade hast du keine Schwächen. Gut gemacht!";

        // {0} is how many more there are.
        public const string More = "Weitere anzeigen ({0})";

        public const string Less = "Weniger anzeigen";
    }

    // #567: the numbers on Home. No praise, no goal, no comparison, not even with yesterday.
    public static class Numbers
    {
        public const string Heading = "Deine Zahlen";

        // {0} is the time today, {1} the time this week
        public const string Time = "Lernzeit: heute {0}, Woche {1}";

        public const string Minutes = "{0} Min.";

        public const string Hours = "{0} Std. {1} Min.";

        public const string UnderAMinute = "unter 1 Min.";

        // Screen readers get the time in full words
        public const string UnderAMinuteSpoken = "unter 1 Minute";

        public const string HourSpoken = "Stunde";

        public const string HoursSpoken = "Stunden";

        public const string Answered = "Beantwortete Fragen";

        public const string Accuracy = "Richtig beantwortet";

        public const string Percent = "{0} %";

        public const string Span = "In den letzten 12 Monaten";

        public const string Strongest = "Das sitzt am besten";

        public const string Weakest = "Hier bringt Üben am meisten";

        public const string More = "Mehr anzeigen";

        public const string Less = "Weniger anzeigen";

        public const string Empty =
            "Sobald du lernst, siehst du hier deine Lernzeit, deine beantworteten Fragen und deine stärksten Themen.";

        public const string NoAnswers = "Nach den ersten Fragen siehst du hier, wie viel du richtig hattest und was schon sitzt.";

        public const string LoadFailed = "Deine Zahlen ließen sich gerade nicht laden.";

        public const string TimeFailed = "Deine Lernzeit ließ sich gerade nicht laden.";

        public const string AnswersFailed = "Deine Antworten und Themen ließen sich gerade nicht laden.";

        public const string TopicsFailed = "Deine Themen ließen sich gerade nicht laden.";
    }

    // Today's plan on Home.
    public static class Plan
    {
        public const string Updating = "Dein Plan wird gerade aktualisiert …";

        public const string Late = "Dein Plan ist noch nicht aktualisiert.";

        public const string LateHint = "Deine Antworten sind gespeichert. Lade den Plan gleich noch einmal.";

        public const string Learn = "Lernen";

        public const string Review = "Wiederholen";

        public const string Minute = "Minute";

        public const string Minutes = "Minuten";

        // The heading (#382), "Heute 30 Minuten" once there is a plan
        public const string Today = "Heute";

        public const string Block = "Block";

        public const string Blocks = "Blöcken";

        // The countdown to the next exam. {0} is the days, {1} the date, {2} the learning goal.
        public const string ExamInDays = "Noch {0} Tage bis zur Prüfung „{2}“ am {1}";

        // {0} is the date, {1} the learning goal.
        public const string ExamTomorrow = "Morgen ist die Prüfung „{1}“, am {0}";

        // {0} is the learning goal.
        public const string ExamToday = "Heute ist die Prüfung „{0}“";

        // Only for screen readers, in front of a block's learning goal.
        public const string GoalLabel = "Lernziel:";

        // A block whose topic Knowledge doesn't name (yet).
        public const string UnnamedTopic = "Thema ohne Namen";

        public const string LoadFailed = "Dein Plan für heute ließ sich gerade nicht laden.";

        // After the plan came late, not after a failure (Connection.Retry).
        public const string Reload = "Erneut laden";

        public const string NoTopics = "Für heute ist noch nichts geplant.";

        public const string NoTopicsHint = "Füge einen Text ein, aus dem du lernen willst. Aus seinen Themen entsteht dein Plan.";

        public const string NoTopicsLink = "Text einfügen";

        public const string QuestionsPending = "Deine Fragen entstehen gerade.";

        public const string QuestionsPendingHint =
            "Das dauert meist ein paar Minuten. Schau danach wieder vorbei, dann steht hier dein Plan.";

        public const string QuestionsPendingLink = "Zu deinen Themen";

        public const string AllMastered = "Für heute steht nichts an.";

        public const string AllMasteredHint = "Deine Themen sitzen gerade. Mit einem neuen Text kommen neue Themen dazu.";

        public const string AllMasteredLink = "Neuen Text einfügen";

        public const string ExamDay = "Heute ist deine Prüfung.";

        public const string ExamDayHint = "Deshalb steht heute nichts im Plan. Viel Erfolg!";

        public const string ExamOver = "Der Prüfungstermin ist vorbei.";

        public const string ExamOverHint =
            "Dafür ist nichts mehr geplant. Ändere den Termin oder leg ein neues Lernziel an, wenn du weiterlernen willst.";

        public const string ToGoals = "Zu deinen Lernzielen";

        // No blocks, for a reason this client doesn't know yet.
        public const string Nothing = "Für heute ist nichts geplant.";

        public const string NothingLink = "Zu deinen Themen";

        // #385: no learning goal yet, the plan has nothing to follow.
        public const string NoGoal = "Du hast noch kein Lernziel.";

        public const string NoGoalHint = "Leg ein Lernziel an und füge Material hinzu. Aus seinen Themen entsteht dein Plan.";

        public const string NoGoalLink = "Lernziel anlegen";

        // #385: material still in the analysis. {0} is its title.
        public const string Analyzing = "„{0}“ wird gerade analysiert.";

        public const string AnalyzingHint = "Sobald die Themen da sind, entsteht daraus dein Plan.";

        public const string AnalyzingLink = "Zum Stand der Analyse";

        // #383: the ring above the list. {0} done, {1} all blocks, {2} "Block" or "Blöcken".
        public const string Progress = "{0} von {1} {2} erledigt";

        // On a block whose session was finished today.
        public const string Done = "Erledigt";

        // #529: why a block is in the plan, in place of Learn and Review. Only screen readers get the label.
        public const string ReasonLabel = "Grund:";

        public const string ReasonDue = "Wiederholung fällig";

        public const string ReasonWeakness = "Braucht noch Übung";

        public const string ReasonNew = "Neues Thema";

        public const string ReasonContinue = "Angefangenes Thema";

        // {0} is the days, two or more
        public const string ReasonExamInDays = "Prüfung in {0} Tagen";

        public const string ReasonExamTomorrow = "Prüfung morgen";

        // On a block of a later day, counted from that day
        public const string ReasonDaysBeforeExam = "{0} Tage vor der Prüfung";

        public const string ReasonDayBeforeExam = "Am Tag vor der Prüfung";

        // #383: every block of today is done.
        public const string GoalReached = "Tagesziel geschafft!";

        public const string GoalReachedHint = "Alle Blöcke für heute sind erledigt. Gut gemacht.";

        // #385: nothing open today, a bonus review is possible (started with #409).
        public const string Bonus = "Wenn du magst, ist noch eine Bonus-Wiederholung möglich.";

        // #409: the main button on Home, one label for each case.
        public const string LearnNow = "Jetzt lernen";

        public const string StartBonus = "Bonus-Wiederholung starten";

        public const string MasteryUnavailable = "Dein Lernstand ist gerade nicht abrufbar, die Reihenfolge ist deshalb vorläufig.";

        public const string CardsUnavailable = "Deine fälligen Karten sind gerade nicht abrufbar. Lernen kannst du trotzdem.";

        // Followed by the names of the topics.
        public const string Shortened = "Die Zeit reicht gerade nicht für jedes Thema. Ohne Lernzeit bleiben diesmal:";

        // Followed by the names of the topics.
        public const string NotReady = "Zu diesen Themen entstehen die Fragen noch. Sie kommen in den Plan, sobald die Fragen da sind:";

        // {0} is how many blocks today has.
        public const string AllBlocks = "Alle {0} Blöcke zeigen";

        public const string FewerBlocks = "Weniger Blöcke zeigen";

        // The link from Home to the page with the whole week.
        public const string WeekLink = "Ganzen Plan ansehen";
    }

    // The page /plan with the days from today on (#379). Kinds, minutes and hints as in Plan.
    public static class Week
    {
        public const string Heading = "Dein Plan";

        public const string LoadFailed = "Dein Plan ließ sich gerade nicht laden.";

        public const string Today = "Heute";

        // A day of the list without blocks.
        public const string FreeDay = "Nichts geplant.";

        // Next to a block whose topic got less time than it needs.
        public const string ShortenedMark = "gekürzt";

        public const string NoTopics = "Noch gibt es keinen Plan.";

        public const string NoTopicsHint = "Leg ein Lernziel an und füge Material hinzu. Aus seinen Themen entsteht dein Plan.";

        public const string NoTopicsLink = "Lernziel anlegen";

        public const string AllMastered = "In den nächsten Tagen steht nichts an.";

        public const string Nothing = "In den nächsten Tagen ist nichts geplant.";
    }

    // The assistant for a new learning goal. Option texts are keyed by the values in LearningGoalValues.
    public static class Goal
    {
        public const string Heading = "Neues Lernziel";

        // {0} is the step, {1} how many there are.
        public const string StepOf = "Schritt {0} von {1}";

        public const string KindStep = "Art des Lernziels";

        public const string AboutStep = "Worum es geht";

        public const string LevelStep = "Stufe und Sprache";

        public const string SummaryStep = "Überblick";

        public const string TopicsStep = "Themen";

        public const string TopicsLabel = "Themen";

        // {0} counts the fields from 1.
        public const string TopicLabel = "Thema {0}";

        public const string TopicsHint =
            "Freiwillig. Trag Themen ein, die du schon kennst, zum Beispiel aus dem Lehrplan. Weitere erkennt Edvaniq aus deinen Texten.";

        public const string MoreTopic = "Weiteres Thema";

        // Same words as Topic.CheckName in Knowledge, TopicValuesTests checks it.
        public const string TopicTooLong = "Der Name ist zu lang. Erlaubt sind höchstens 80 Zeichen.";

        public const string TopicsAdded = "Deine Themen stehen jetzt in deiner Themenübersicht.";

        public const string TopicsFailed = "Nicht alle Themen ließen sich anlegen. Dein Lernziel ist gespeichert, diese Themen fehlen noch:";

        public const string TopicsRetry = "Fehlende Themen anlegen";

        public const string TopicsRejected = "Diese Themen hat Edvaniq nicht angenommen:";

        public const string TopicsSignedOut =
            "Deine Anmeldung ist abgelaufen, bevor alle Themen angelegt waren. Dein Lernziel ist gespeichert, diese Themen fehlen noch:";

        public const string KindLabel = "Wie lernst du?";

        public const string KindHint = "Bei einer Prüfung fragt Edvaniq nach ihrer Art und, wenn du ihn kennst, nach dem Termin.";

        public const string ExamPreparation = "Prüfungsvorbereitung";

        public const string FreeLearning = "Freies Lernen";

        public const string NameLabel = "Name";

        public const string NameHint = "Zum Beispiel: Biologie-Klausur oder C# lernen.";

        public const string ExamTypeLabel = "Art der Prüfung";

        public const string ExamDateLabel = "Prüfungstermin";

        public const string ExamDateHint = "Freiwillig, wenn du ihn schon kennst.";

        public const string GoalLabel = "Dein Ziel";

        public const string GoalHint = "Freiwillig, zum Beispiel: mindestens eine 2.";

        public const string LevelLabel = "Stufe";

        public const string LevelHint = "Danach richten sich Themen und Fragen.";

        public const string OutputLanguageLabel = "Sprache der Themen und Fragen";

        public const string NoAnswer = "Keine Angabe";

        public const string Next = "Weiter";

        public const string Back = "Zurück";

        public const string Save = "Speichern";

        public const string Saving = "Wird gespeichert …";

        public const string Saved = "Dein Lernziel ist gespeichert.";

        // #280: the material step after saving, skippable
        public const string MaterialStep = "Material hinzufügen";

        public const string MaterialSkip = "Überspringen";

        public const string ToTopics = "Weiter zu deinen Themen";

        public const string SaveFailed = "Dein Lernziel ließ sich gerade nicht speichern.";

        public const string Kept = "Dein Lernziel ist noch nicht gespeichert. Deine Eingaben bleiben hier, bis du dich neu angemeldet hast.";

        public const string DraftBack = "Deine Eingaben von vorhin sind noch da. Prüf sie und speichere das Lernziel.";

        // Same words as Planning's LearningGoalFields, LearningGoalValuesTests checks it.
        public const string KindMissing = "Wähle, ob du auf eine Prüfung lernst oder frei lernst.";

        public const string NameMissing = "Gib dem Lernziel einen Namen.";

        public const string NameTooLong = "Der Name darf höchstens 80 Zeichen lang sein.";

        public const string ExamTypeMissing = "Wähle die Art der Prüfung.";

        public const string GoalTooLong = "Das Ziel darf höchstens 200 Zeichen lang sein.";

        public static readonly IReadOnlyDictionary<string, string> ExamTypes = new Dictionary<string, string>
        {
            ["Ex"] = "Ex (Stegreifaufgabe)",
            ["Schulaufgabe"] = "Schulaufgabe",
            ["Klausur"] = "Klausur",
            ["Ihk"] = "IHK-Prüfung",
            ["Other"] = "Andere Prüfung",
        };

        public static readonly IReadOnlyDictionary<string, string> Levels = new Dictionary<string, string>
        {
            ["LowerSecondary"] = "Unterstufe",
            ["MiddleSecondary"] = "Mittelstufe",
            ["UpperSecondary"] = "Oberstufe",
            ["Apprenticeship"] = "Ausbildung",
            ["University"] = "Studium",
            ["SelfLearner"] = "Selbst lernend",
        };

        public static readonly IReadOnlyDictionary<string, string> OutputLanguages = new Dictionary<string, string>
        {
            ["de"] = "Deutsch",
            ["en"] = "Englisch",
        };
    }

    // The settings page. The daily budget holds for all learning goals together (#512).
    public static class Budget
    {
        public const string PageHeading = "Einstellungen";

        public const string Heading = "Tägliche Lernzeit";

        public const string LoadFailed = "Deine Lernzeit ließ sich gerade nicht laden.";

        public const string Label = "Lernzeit pro Tag (Minuten)";

        public const string Hint = "Gilt für jeden Tag und alle Lernziele zusammen. Erlaubt sind 1 bis 720 Minuten.";

        public const string IsDefault = "Das ist die Voreinstellung. Speichere deinen eigenen Wert, wenn du mehr oder weniger Zeit hast.";

        public const string Mixed = "Du hast für einzelne Tage unterschiedliche Zeiten gespeichert. Speichern setzt alle Tage auf diesen Wert.";

        public const string Save = "Speichern";

        public const string Saving = "Wird gespeichert …";

        // {0} is the minutes.
        public const string Saved = "Gespeichert. Dein Plan für heute rechnet jetzt mit {0} Minuten.";

        public const string ToPlan = "Zum Plan für heute";

        public const string NotThrough = "Die Lernzeit wurde nicht gespeichert. Edvaniq ist gerade nicht erreichbar. Versuch es gleich noch einmal.";

        public static string SavedWith(int minutes) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, Saved, minutes);
    }

    // Changing the password on the settings page (#254). Identity's sentences for a wrong current password and for the
    // rules of the new one come from the problem and show at their field.
    public static class Password
    {
        public const string Heading = "Passwort ändern";

        public const string CurrentLabel = "Aktuelles Passwort";

        public const string NewLabel = "Neues Passwort";

        public const string NewHint = "Mindestens 12 und höchstens 256 Zeichen.";

        public const string RepeatLabel = "Neues Passwort wiederholen";

        public const string CurrentMissing = "Gib dein aktuelles Passwort ein.";

        public const string NewMissing = "Gib ein neues Passwort ein.";

        public const string Mismatch = "Die beiden neuen Passwörter sind nicht gleich.";

        public const string Save = "Passwort ändern";

        public const string Saving = "Wird geändert …";

        public const string Changed = "Dein Passwort ist geändert.";

        public const string Limited = "Zu viele Versuche. Warte einen Moment und versuch es dann noch einmal.";

        public const string NotThrough = "Dein Passwort wurde nicht geändert. Edvaniq ist gerade nicht erreichbar. Versuch es gleich noch einmal.";

        public const string AccountGone = "Dein Passwort wurde nicht geändert. Dieses Konto gibt es nicht mehr.";
    }

    // #536: nothing here claims more than the client knows
    public static class Deletion
    {
        public const string Heading = "Konto löschen";

        public const string Intro = "Du kannst dein Konto jederzeit selbst löschen. Auf der nächsten Seite steht zuerst, was dabei passiert.";

        public const string WhatGoes = "Das wird gelöscht:";

        public static readonly IReadOnlyList<string> Items =
        [
            "dein Konto mit E-Mail-Adresse, Spitzname und Geburtsjahr",
            "deine Lernziele und dein Plan",
            "deine Texte und Dateien mit den Themen, Fragen, Karteikarten und Zusammenfassungen daraus",
            "deine Antworten und dein Lernstand",
        ];

        public const string Consequences = "Du wirst überall abgemeldet. Deine Daten werden kurz danach gelöscht. In Sicherungskopien bleiben sie noch eine Weile, dann verschwinden sie auch dort.";

        public const string NewAccount = "Für ein neues Konto brauchst du einen neuen Einladungscode.";

        public const string PasswordLabel = "Dein Passwort";

        public const string PasswordHint = "Das Löschen lässt sich nicht rückgängig machen.";

        public const string PasswordMissing = "Gib dein Passwort ein, um dein Konto zu löschen.";

        public const string Confirm = "Konto endgültig löschen";

        public const string Deleting = "Wird gelöscht …";

        public const string Cancel = "Abbrechen";

        public const string PasswordInvalid = "Dein Passwort stimmt nicht. Dein Konto wurde nicht gelöscht.";

        public const string Locked = "Zu viele Versuche. Dein Konto wurde nicht gelöscht. Versuch es später noch einmal.";

        public const string TeamAccount = "Dieses Konto verwaltet das Edvaniq-Team. Du kannst es nicht selbst löschen.";

        public const string Refused = "Dein Konto wurde nicht gelöscht. Versuch es später noch einmal.";

        public const string Unclear = "Wir haben keine Antwort bekommen. Vielleicht ist dein Konto schon gelöscht, vielleicht noch nicht. Versuch es noch einmal, dabei kann nichts doppelt passieren.";

        public const string DoneHeading = "Dein Konto ist gelöscht";

        public const string Done = "Du bist abgemeldet. Deine übrigen Daten werden jetzt gelöscht. In Sicherungskopien bleiben sie noch eine Weile. Danke, dass du Edvaniq ausprobiert hast.";

        public const string ToStart = "Zur Startseite";

        public const string SignedOutHeading = "Du bist abgemeldet";

        public const string SignedOutUnclear = "Wir wissen nicht sicher, ob dein Konto gelöscht ist. Melde dich an, um es zu prüfen: Klappt das mit deinem richtigen Passwort nicht mehr, ist dein Konto sehr wahrscheinlich gelöscht.";

        public const string ToLogin = "Anmelden";

        public const string Neutral = "Eine Bestätigung steht hier nur direkt nach dem Löschen. Hast du dein Konto gerade gelöscht, bleibt es dabei.";

        public const string StillSignedIn = "Du bist angemeldet. Dein Konto kannst du in den Einstellungen löschen.";

        public const string ToSettings = "Zu den Einstellungen";
    }

    // #515: more to learn than fits in before the exam. {0} is the goal, for Several their number.
    public static class Overbooked
    {
        public const string Budget = "Für „{0}“ ist mehr zu lernen, als bis zur Prüfung in deine Lernzeit passt.";

        public const string ExamClose = "Die Prüfung zu „{0}“ ist schon nah. Dein Plan setzt auf Wiederholen.";

        public const string Several = "Bei {0} Lernzielen passt bis zur Prüfung nicht alles in deine Lernzeit.";

        public const string SeePlan = "Im Plan ansehen";

        public const string BudgetTitle = "{0}: Nicht alles passt in deine Lernzeit";

        public const string BudgetHint = "Dein Plan nimmt zuerst dran, was dir am meisten bringt. Mit mehr Lernzeit am Tag passt mehr hinein.";

        public const string ExamCloseTitle = "{0}: Die Prüfung ist schon nah";

        public const string ExamCloseHint = "Dein Plan setzt jetzt auf Wiederholen, weitere neue Themen kommen nicht mehr dazu. Stimmt der Termin noch?";

        public const string WithoutTime = "Noch ohne Lernzeit:";

        public const string MoreTopics = "Weitere Themen: {0}";

        public const string MoreTime = "Lernzeit anpassen";

        public const string CheckExam = "Prüfungstermin prüfen";
    }

    // The overview of the learning goals.
    public static class GoalList
    {
        public const string Heading = "Deine Lernziele";

        public const string LoadFailed = "Deine Lernziele ließen sich gerade nicht laden.";

        public const string Empty = "Du hast noch kein Lernziel.";

        public const string EmptyHint = "Leg eins an, dann planst du darauf hin: für eine Prüfung oder um frei zu lernen.";

        public const string Create = "Lernziel anlegen";

        public const string New = "Neues Lernziel";

        public const string Material = "Material und Themen";

        // #280: back from the assistant without material
        public const string MaterialLater =
            "Material kannst du jederzeit nachholen: über „Material und Themen“ an deinem Lernziel.";

        // The goal's name follows for screen readers.
        public const string Edit = "Bearbeiten";

        // {0} is the exam type, {1} the date.
        public const string ExamOn = "{0} am {1}";

        // {0} is the exam type.
        public const string ExamWithoutDate = "{0}, noch ohne Termin";

        public const string Completed = "Beendet";

        public const string ExamOver = "Termin vorbei";

        // 0 minutes, 1 unit
        public const string Share = "Anteil an deiner Lernzeit heute: {0} {1}";

        public const string NoShare = "Heute ist hier nichts eingeplant.";
    }

    // #558: the page from a new goal to its first session
    public static class GoalStart
    {
        public const string Heading = "Dein Start";

        public const string LoadFailed = "Dein Start ließ sich gerade nicht laden.";

        // A step on the way, also the text of its button
        public const string Assessment = "Themen einschätzen";

        public const string Preparing = "Deine erste Session entsteht gerade.";

        public const string Ready = "Deine erste Session ist bereit.";

        public const string NotToday = "Für dieses Lernziel steht heute nichts im Plan.";

        public const string Completed = "Du hast dieses Lernziel beendet.";

        public const string Voluntary = "Freiwillig";

        // The pages that need a goal first, the title is Plan.NoGoal
        public const string NoGoalHint = "Leg eins an oder sieh dich mit dem Demo-Lernziel um.";

        public static string Next(string step) => $"Als Nächstes: {step}";
    }

    // #521: asks on Home what comes after the exam
    public static class ExamOver
    {
        // {0} is the goal's name.
        public const string Heading = "Geschafft: Der Termin für „{0}“ ist vorbei.";

        public const string Question =
            "Schön, dass du drangeblieben bist. Möchtest du das Lernziel beenden oder mit einem neuen Termin weiterlernen?";

        public const string Kept = "Beim Beenden bleiben dein Material, deine Karten und dein Lernstand erhalten.";

        public const string Complete = "Lernziel beenden";

        public const string NewDate = "Neuer Termin";

        public const string Later = "Später entscheiden";

        public const string DateLabel = "Neuer Prüfungstermin";

        public const string DateMissing = "Wähle einen Termin aus.";

        // Planning's words for the same date
        public const string DatePast = "Der Prüfungstermin darf nicht in der Vergangenheit liegen.";

        public const string Save = "Termin speichern";

        public const string Back = "Zurück";

        public const string Saving = "Wird gespeichert …";

        public const string Failed = "Das hat gerade nicht geklappt.";

        public const string Extended = "Dieses Lernziel hat inzwischen einen neuen Termin und läuft weiter.";

        public const string GoOn = "Weiter";

        public const string ChangedHint = "Dein neuer Termin ist noch nicht gespeichert. Speichere ihn einfach noch einmal.";
    }

    // Changing a goal (#517), its fields are named as in Goal.
    public static class GoalEdit
    {
        public const string Heading = "Lernziel bearbeiten";

        public const string LevelNote = "Eine Änderung gilt für Material, das danach analysiert wird.";

        public const string TopicsHint = "Im Themenverzeichnis kannst du Themen hinzufügen, umbenennen und ausblenden.";

        public const string ToTopics = "Zum Themenverzeichnis";

        public const string LoadFailed = "Dein Lernziel ließ sich gerade nicht laden.";

        public const string Saved = "Deine Änderungen sind gespeichert.";

        public const string SavedHint = "Dein Plan richtet sich ab jetzt danach.";

        public const string ToPlan = "Zu deinem Plan";

        public const string ToGoals = "Zu deinen Lernzielen";

        public const string Gone = "Dieses Lernziel gibt es nicht mehr.";

        public const string Changed = "Dieses Lernziel wurde inzwischen woanders geändert.";

        public const string ChangedHint =
            "Deine Änderungen sind nicht gespeichert. Lade den neuen Stand und trag sie dort noch einmal ein.";

        public const string Reload = "Neuen Stand laden";

        public const string LeaveQuestion = "Änderungen verwerfen?";

        public const string LeaveHint = "Du hast Änderungen, die noch nicht gespeichert sind.";

        public const string Stay = "Weiter bearbeiten";

        public const string Discard = "Verwerfen";

        public const string Kept = "Deine Änderungen sind noch nicht gespeichert. Sie bleiben hier, bis du dich neu angemeldet hast.";

        public const string DraftBack = "Deine Änderungen von vorhin sind noch da. Prüf sie und speichere sie.";
    }

    // #522: what is the same for a document stands in MaterialList.
    public static class GoalDeletion
    {
        public const string Delete = "Lernziel löschen";

        public static readonly IReadOnlyList<string> Goes =
        [
            "dein Material",
            "alle Themen, auch selbst angelegte",
            "Fragen, Zusammenfassungen und die Karten daraus",
            "dein Lernstand und dein Fortschritt",
        ];

        public static string OwnCards(int count) => count == 1
            ? "Zu diesem Lernziel gibt es eine Karte von dir. Was soll mit ihr passieren?"
            : $"Zu diesem Lernziel gibt es {count} Karten von dir. Was soll mit ihnen passieren?";

        public const string OwnCardsUnknown = "Karten, die du selbst geschrieben hast, bleiben erhalten.";

        public const string Deleted = "Dein Lernziel ist gelöscht. Material und Themen verschwinden in den nächsten Minuten.";

        public const string Unclear =
            "Wir haben keine Antwort bekommen. Vielleicht ist das Lernziel schon gelöscht. Versuch es noch einmal, dabei kann nichts doppelt passieren.";
    }

    // #548: the user's own rating before the first answer.
    public static class SelfAssessment
    {
        public const string Heading = "Vorwissen einschätzen";

        public const string Intro =
            "Wie gut kennst du diese Themen schon? Deine Einschätzung bestimmt, wo dein Lernstand anfängt. Danach zählen deine Antworten.";

        public const string Voluntary = "Das ist freiwillig. Du kannst Themen auslassen und später hier weitermachen.";

        public const string ScaleHeading = "So ist die Skala gemeint";

        // From 1 to 5, in this order.
        public static readonly IReadOnlyList<string> Levels =
            ["noch nie gehört", "schon mal gehört", "teilweise verstanden", "gut verstanden", "sicher beherrscht"];

        public const string OpenHeading = "Noch nicht eingeschätzt";

        public const string RatedHeading = "Schon eingeschätzt";

        public const string AddedHeading = "Neu dazugekommen";

        public const string TopicsHeading = "Deine Themen";

        public const string LockedHeading = "Hier zählen jetzt deine Antworten";

        public const string NotRated = "keine Einschätzung";

        public const string Save = "Speichern";

        public const string SaveAndNext = "Speichern und weiter";

        public const string Saving = "Wird gespeichert …";

        public const string Skip = "Überspringen";

        public const string Next = "Weiter";

        public const string StillNew = "Einige Themen sind ganz neu. Edvaniq versucht es gleich noch einmal.";

        public const string NotYet =
            "Einige Themen sind ganz neu und ließen sich noch nicht speichern. Deine Auswahl bleibt stehen, versuch es gleich noch einmal.";

        public const string NowLocked = "Bei diesen Themen zählen schon deine Antworten, deine Auswahl ist dort nicht gespeichert:";

        public const string TopicsGone = "Diese Themen gibt es nicht mehr:";

        public const string SaveFailed = "Deine Einschätzung ließ sich gerade nicht speichern.";

        public const string LoadFailed = "Deine Themen ließen sich gerade nicht laden.";

        public const string Kept = "Deine Einschätzung ist noch nicht gespeichert. Sie bleibt hier, bis du dich neu angemeldet hast.";

        public const string DraftBack = "Deine Auswahl von vorhin ist noch da. Prüf sie und speichere sie.";

        public const string LeaveHint = "Deine Einschätzung ist noch nicht gespeichert.";

        public const string Analyzing = "Eine Analyse läuft noch. Neue Themen erscheinen hier von selbst.";

        public const string Added = "Neue Themen sind dazugekommen. Sie stehen am Ende der Liste.";

        public const string Waiting = "Deine Themen entstehen gerade.";

        public const string WaitingHint = "Sobald sie da sind, erscheinen sie hier von selbst.";

        public const string Slow = "Die Analyse dauert länger als sonst.";

        public const string SlowHint = "Du kannst noch einmal prüfen oder die Themen später einschätzen.";

        public const string Empty = "Hier gibt es noch keine Themen.";

        public const string EmptyHint = "Füge Material hinzu, dann kannst du die Themen daraus einschätzen.";

        public static string Level(int rating) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}, {1}", rating, Levels[rating - 1]);

        public static string RatedAs(int rating) => $"Deine Einschätzung: {Level(rating)}";

        // Behind the link, topics without a rating.
        public static string Open(int count) => count == 1 ? "1 Thema offen" : $"{count} Themen offen";
    }

    // #552: the short test after the self assessment.
    public static class Placement
    {
        public const string Heading = "Kurztest";

        // The link to it.
        public const string Take = "Kurztest machen";

        public const string Intro = "Ein paar Fragen zu deinen Themen zeigen, was du schon kannst. Das ist freiwillig.";

        public const string Rules = "Die Lösungen siehst du am Ende. Eine gespeicherte Antwort lässt sich nicht mehr ändern.";

        public const string Pause =
            "Du kannst jederzeit aufhören und später weitermachen. Abschließen kannst du den Kurztest einmal je Lernziel.";

        // The first answers lock the rating (#547)
        public const string RateFirst =
            "Schätz dein Vorwissen am besten vorher ein, danach geht das für die abgefragten Themen nicht mehr.";

        public const string Start = "Kurztest starten";

        public const string GoOn = "Weitermachen";

        public const string Save = "Antwort speichern";

        public const string LeaveOut = "Auslassen";

        public const string Later = "Später weitermachen";

        public const string AnswerOpen = "Offene Fragen beantworten";

        public const string Finish = "Kurztest abschließen";

        public const string Done = "Geschafft, das war der Kurztest.";

        public const string DoneHint =
            "Danke für deine Antworten. Er zählt nicht als Note, und was noch neu für dich ist, lernst du Schritt für Schritt.";

        public const string ShowAnswers = "Antworten ansehen";

        public const string Right = "Richtig";

        public const string NotRight = "Nicht richtig";

        public const string NotAnswered = "Nicht beantwortet";

        public const string YourAnswer = "Deine Antwort:";

        public const string Solution = "Lösung:";

        public const string DoneBefore = "Diesen Kurztest hast du schon gemacht.";

        public const string QuestionGone = "Diese Frage gibt es nicht mehr. Es geht mit der nächsten weiter.";

        public const string NotAvailable = "Der Kurztest ist gerade nicht verfügbar.";

        public const string NotAvailableHint = "Du kannst ohne ihn weitermachen.";

        public const string LoadFailed = "Der Kurztest ließ sich gerade nicht laden.";

        public const string FinishFailed = "Der Kurztest ließ sich gerade nicht abschließen. Deine Antworten sind gespeichert.";

        public const string LeaveHint = "Deine Antwort auf diese Frage ist noch nicht gespeichert.";

        public static string LeftOut(int count) => count == 1 ? "Du hast 1 Frage ausgelassen." : $"Du hast {count} Fragen ausgelassen.";
    }

    // The topic directory (#294).
    public static class TopicDirectory
    {
        public const string Heading = "Themenverzeichnis";

        public const string Link = "Themenverzeichnis";

        public const string AllGoals = "Alle Lernziele";

        public const string AiHintTitle = "Von der KI vorgeschlagen";

        public const string AiHint =
            "Themen und Kernbegriffe hat die KI aus deinem Material erkannt. Die KI kann sich irren, prüf deshalb, ob sie zu deinem Material passen.";

        public const string LoadFailed = "Das Themenverzeichnis ließ sich gerade nicht laden.";

        public const string Analyzing = "Die Analyse läuft noch.";

        public const string AnalyzingHint = "Sobald dein Material ausgewertet ist, stehen die Themen hier.";

        public const string ToMaterial = "Zum Material";

        public const string NoTopicsYet = "Aus deinem Material sind noch keine Themen entstanden.";

        public const string AnalysisFailedHint = "Schau beim Material nach, woran es liegt.";

        public const string MoreMaterialHint = "Füge mehr Material hinzu, dann erkennt Edvaniq daraus Themen.";

        public const string AllHidden = "Alle Themen sind ausgeblendet.";

        public const string AllHiddenHint = "Blende eins wieder ein, wenn du damit lernen willst.";

        public const string ShowHidden = "Ausgeblendete Themen zeigen";

        public const string NoMaterial = "Du hast noch kein Material.";

        public const string NoMaterialHint = "Füge einen Text ein oder lade eine Datei hoch, dann erkennt Edvaniq daraus die Themen.";

        public const string AddMaterial = "Material hinzufügen";

        public const string DetailsLoading = "Details werden geladen …";

        public const string DetailsFailed = "Die Details zu diesem Thema ließen sich gerade nicht laden.";

        public const string Terms = "Kernbegriffe";

        public const string NoTerms = "Zu diesem Thema gibt es keine Kernbegriffe.";

        public const string Sources = "Wo es steht";

        public const string NoSources = "Zu diesem Thema gibt es keinen Abschnitt aus deinem Material.";

        // {0} is the first page, {1} the last.
        public const string Pages = "S. {0}–{1}";

        // {0} is the page.
        public const string Page = "S. {0}";

        // {0} counts from 1.
        public const string Section = "Abschnitt {0}";

        // {0} is the number of hidden topics.
        public const string Hidden = "Ausgeblendete Themen ({0})";

        public const string HiddenHint = "Diese Themen hast du ausgeblendet.";

        public const string HiddenPauses = "Üben und Karten lernen kannst du wieder, sobald das Thema eingeblendet ist.";

        // {0} is the name of the upper topic.
        public const string SubtopicOf = "Unterthema von {0}";
    }

    // Renaming, hiding and adding topics in the directory (#295).
    public static class TopicEditing
    {
        public const string AddHeading = "Thema hinzufügen";

        public const string NameLabel = "Name";

        public const string GoalLabel = "Lernziel";

        public const string Add = "Hinzufügen";

        // {0} is the new topic.
        public const string Added = "„{0}“ ist hinzugefügt.";

        public const string GoalMissing = "Wähl das Lernziel, zu dem das Thema gehört.";

        public const string NoGoal = "Themen gehören zu einem Lernziel. Leg zuerst eins an.";

        public const string NoGoalLink = "Lernziel anlegen";

        public const string Rename = "Umbenennen";

        public const string NewNameLabel = "Neuer Name";

        public const string Save = "Speichern";

        public const string Cancel = "Abbrechen";

        // {0} is the new name.
        public const string Renamed = "Das Thema heißt jetzt „{0}“.";

        public const string Hide = "Ausblenden";

        public const string Show = "Einblenden";

        // {0} is the topic.
        public const string HiddenOne = "„{0}“ ist ausgeblendet.";

        // {0} is the topic, {1} the number of its subtopics.
        public const string HiddenWithSubtopics = "„{0}“ ist samt {1} Unterthemen ausgeblendet.";

        public const string HiddenWithOneSubtopic = "„{0}“ ist samt 1 Unterthema ausgeblendet.";

        public const string HiddenWhere = "Du findest es unter „Ausgeblendete Themen“ am Ende der Seite.";

        public const string Undo = "Rückgängig";

        // {0} is the topic.
        public const string Shown = "„{0}“ ist wieder eingeblendet.";

        public const string AddSubtopic = "Unterthema hinzufügen";

        public const string SubtopicNameLabel = "Name des Unterthemas";

        // Same words as Topic.CheckName in Knowledge, TopicValuesTests checks it.
        public const string NameEmpty = "Der Name ist leer. Gib dem Thema einen Namen.";

        public const string NameTaken = "Ein Thema mit diesem Namen gibt es hier schon, vielleicht unter den ausgeblendeten. Wähl einen anderen Namen.";

        public const string ParentHidden = "Das übergeordnete Thema ist ausgeblendet. Blende zuerst das übergeordnete Thema ein.";

        public const string Busy = "Das ging gerade nicht, deine Themen wurden zur selben Zeit geändert.";

        public const string TryAgain = "Nochmal versuchen";

        public const string Gone = "Dieses Thema gibt es nicht mehr, vielleicht wurde sein Material gelöscht.";

        public const string Reload = "Neu laden";

        public const string NotThrough = "Die Änderung ist nicht angekommen.";
    }

    // A limit or the pause of the AI stops a text, a file or a new try. Content says why in its answer (#307), this is
    // only for an answer without a sentence of its own.
    public static class Limit
    {
        public const string Reached = "Gerade ist ein Kontingent erreicht. Versuch es später noch einmal.";

        public static IReadOnlyList<string> Or(IReadOnlyList<string>? messages) => messages is { Count: > 0 } ? messages : [Reached];
    }

    // Starting a failed analysis again on the topics page.
    public static class Retry
    {
        public const string Button = "Erneut analysieren";

        public const string Starting = "Wird gestartet …";

        public const string NotThrough = "Der neue Versuch ließ sich gerade nicht starten.";
    }

    // Uploading a file on the topics page. The messages for a refused file match Content's words.
    public static class Upload
    {
        public const string Heading = "Datei hochladen";

        public const string Label = "Datei auswählen";

        public const string Hint = "Dateien mit .pdf, .docx, .txt oder .md, höchstens 20 MB.";

        // What is left of the pages for today (#307), texts count too. The study day ends at 04:00, so the next 04:00 is
        // always when it goes on.
        public static string PagesLeft(int left, int perDay) =>
            left == 1 ? $"Heute ist noch 1 von {perDay} Seiten frei." : $"Heute sind noch {left} von {perDay} Seiten frei.";

        public const string NoPagesLeft = "Für heute sind keine Seiten mehr frei. Ab 04:00 Uhr geht es weiter.";

        // Under the file field (#312): the content goes to an AI.
        public const string NoPersonalData =
            "Lade nur Dateien ohne persönliche Daten hoch, also ohne Namen, Adressen oder Telefonnummern. Eine KI wertet den Inhalt aus.";

        public const string Button = "Hochladen";

        public const string Sending = "Wird hochgeladen …";

        public const string NothingChosen = "Wähl zuerst eine Datei aus.";

        // Same words as the web host's UploadLimit.TooLarge and Content's FileCheck.TooLarge.
        public const string TooLarge = "Die Datei ist zu groß. Erlaubt sind höchstens 20 MB.";

        public const string Unsupported =
            "Dieser Dateityp wird nicht unterstützt. Lade eine Datei mit .pdf, .docx, .txt oder .md hoch.";

        public const string NotThrough = "Die Datei ist nicht angekommen.";
    }

    // When a call or the app itself didn't get through. Never the user's fault.
    public static class Connection
    {
        public const string Retrying = "Wird geladen …";

        // #325: a page keeps asking by itself after a failure
        public const string StillAsking = "Die Seite fragt von selbst weiter nach.";

        public const string BackOnline = "Die Verbindung steht wieder.";

        public const string Advice =
            "Prüf deine Internetverbindung. Steht sie, liegt es an uns: Versuch es in ein paar Sekunden noch einmal.";

        // Around a plain link while the browser app loads: "… und <a>lade die Seite neu</a>."
        public const string LoadingStuck = "Bleibt das so, prüf deine Internetverbindung und";

        public const string LoadingStuckLink = "lade die Seite neu";

        // The button under a view that couldn't load.
        public const string Retry = "Erneut versuchen";
    }

    // #315: under free text an AI can read, goals and topics entered by hand
    public static class PersonalData
    {
        public const string Note =
            "Schreib hier nichts Persönliches hinein, etwa Namen, Adressen oder etwas über deine Gesundheit. Eine KI liest den Text.";
    }

    // #564: only a topic, the AI does the rest
    public static class QuickStart
    {
        public const string Heading = "Mit einem Thema starten";

        public const string TopicLabel = "Was willst du lernen?";

        public const string TopicHint = "Zum Beispiel „Java“. Die KI legt dir ein Lernziel mit Themen, Lerntexten, Fragen und Karten an.";

        public const string TopicMissing = "Gib ein Thema an.";

        public const string Start = "Loslegen";

        public const string Starting = "Wird angelegt …";

        public const string Failed = "Das hat gerade nicht geklappt. Dein Thema steht noch da.";

        public const string Or = "Oder leg dein Lernziel Schritt für Schritt an.";
    }

    // #557: the demo learning goal, author and license as in docs/licenses.md
    public static class Demo
    {
        public const string Question = "Erst mal umsehen?";

        public const string Intro = "Das Demo-Lernziel zeigt dir Edvaniq mit fertigem Material zu Suchen und Sortieren.";

        public const string GoalName = "Demo: Suchen und Sortieren";

        public const string Create = "Demo-Lernziel anlegen";

        public const string Creating = "Wird angelegt …";

        public const string Open = "Zum Demo-Lernziel";

        public const string Source = "Material: Edvaniq-Team, Lizenz CC0 1.0 (gemeinfrei).";

        public const string Failed = "Das Demo-Lernziel ließ sich gerade nicht anlegen.";

        public const string TryAgain = "Das Demo-Lernziel ließ sich gerade nicht anlegen. Versuch es gleich noch einmal.";

        public const string Mark = "Das ist ein Demo-Lernziel.";

        public const string EditLink = "Bearbeiten oder löschen";

        // No AI and no long wait here
        public const string AnalyzingHint = "Die Themen erscheinen hier von selbst.";

        public const string Kind = "Demo-Text";
    }

    // #562: a topic outline for a goal without material
    public static class Outline
    {
        public const string Heading = "Themengerüst";

        public const string Intro = "Die KI schlägt dir Themen vor. Du kannst sie ändern, bevor du sie übernimmst.";

        public const string EntryHint = "Du hast noch kein Material? Lass dir ein Themengerüst vorschlagen.";

        public const string EntryLink = "Themengerüst vorschlagen lassen";

        public const string LessonsLink = "Zu deinen Lerntexten";

        public const string SubjectLabel = "Fach oder Thema";

        public const string GoalLabel = "Dein Ziel";

        public const string GoalHint = "Freiwillig. Was willst du am Ende können?";

        public const string WeeksLabel = "Wie viele Wochen hast du Zeit?";

        public const string Create = "Vorschlag erstellen";

        public const string SubjectMissing = "Gib ein Fach oder Thema an.";

        public const string TooLong = "Der Text ist zu lang. Fass dich etwas kürzer.";

        public const string WeeksInvalid = "Gib die Wochen als ganze Zahl an, höchstens ein Jahr.";

        public const string Writing = "Dein Themengerüst wird erstellt …";

        public const string WritingHint = "Das dauert meist nicht länger als eine Minute.";

        public const string Slow = "Dein Themengerüst braucht gerade länger.";

        public const string SlowHint = "Es wird weiter erstellt. Schau gleich noch einmal nach.";

        public const string CheckAgain = "Noch einmal prüfen";

        public const string OtherGoal = "Für ein anderes Lernziel wird gerade ein Themengerüst erstellt.";

        public const string OtherGoalHint = "Versuch es noch einmal, wenn es fertig ist.";

        public const string Failed = "Das Themengerüst ließ sich nicht erstellen.";

        public const string TryAgain = "Noch einmal";

        public const string ChangeInput = "Eingaben ändern";

        public const string LoadFailed = "Dein Themengerüst ließ sich gerade nicht laden.";

        public const string BackToOutline = "Zurück zu deinem Themengerüst";

        public const string ReplacesChanges = "Ein neuer Vorschlag ersetzt deine Änderungen.";

        // {0} is what the user typed.
        public const string WhichArea = "Was meinst du mit „{0}“?";

        public const string WhichAreaHint = "Wähl einen Bereich, dann schreibt die KI deine Lerntexte.";

        public const string OtherArea = "Etwas anderes";

        public const string Ready = "Dein Themengerüst ist da.";

        public const string ReadyHint =
            "Prüf die Themen und ändere, was nicht passt. Erst wenn du sie übernimmst, gehören sie zu deinem Lernziel.";

        public const string Remove = "Entfernen";

        // {0} is the topic, {1} the number of its subtopics.
        public const string Removed = "„{0}“ ist entfernt.";

        public const string RemovedWithOneSubtopic = "„{0}“ ist samt 1 Unterthema entfernt.";

        public const string RemovedWithSubtopics = "„{0}“ ist samt {1} Unterthemen entfernt.";

        public const string Back = "„{0}“ ist wieder da.";

        public const string NameTaken = "Diesen Namen gibt es in deinem Themengerüst schon. Wähl einen anderen.";

        public const string TopicsFull = "Mehr Themen passen nicht in dein Themengerüst. Entferne eins, dann kannst du ein neues hinzufügen.";

        public const string SubtopicsFull =
            "Mehr Unterthemen passen nicht zu diesem Thema. Entferne eins, dann kannst du ein neues hinzufügen.";

        public const string Empty = "Dein Themengerüst hat keine Themen mehr. Füg eins hinzu oder hol das letzte zurück.";

        public const string LessonsFollow =
            "Edvaniq schreibt danach zu jedem Thema einen Lerntext. Bei vielen Themen dauert das ein paar Tage.";

        public const string Confirm = "Themen übernehmen";

        public const string Confirming = "Wird übernommen …";

        public const string OpenName = "Speichere den Namen oder brich ab, dann kannst du die Themen übernehmen.";

        public const string OpenTopic = "Füg das Thema hinzu oder leer das Feld, dann kannst du die Themen übernehmen.";

        public const string ConfirmFailed = "Die Themen ließen sich gerade nicht übernehmen.";

        public const string ConfirmFailedHint =
            "Deine Änderungen sind noch da. Versuch es noch einmal, dabei kann nichts doppelt passieren.";

        public const string SignedOut = "Die Themen sind noch nicht übernommen, weil deine Anmeldung abgelaufen ist.";

        public const string AlreadyConfirmed = "Dieses Themengerüst hast du schon übernommen.";

        public const string GoalHasLessons = "Zu diesem Lernziel gibt es schon Lerntexte aus einem anderen Themengerüst.";

        public const string GoalHasLessonsHint = "Weitere Themen kannst du im Themenverzeichnis hinzufügen.";

        public const string LeaveHint = "Deine Änderungen am Themengerüst sind noch nicht übernommen.";

        public const string Confirmed = "Deine Themen sind übernommen.";

        public const string ConfirmedHint =
            "Sie stehen jetzt im Themenverzeichnis. Fragen und Zusammenfassungen kommen dazu, sobald der Lerntext zu einem Thema fertig ist.";

        public const string GoesOn = "Du kannst die Seite verlassen, es geht von selbst weiter.";

        public const string LessonsHeading = "Deine Lerntexte";

        // {0} counts the finished ones, {1} all of them.
        public const string LessonsDone = "Fertige Lerntexte: {0} von {1}";

        public const string AllLessonsDone = "Alle Lerntexte sind fertig.";

        public const string LessonDeleted = "Lerntext gelöscht";

        public const string AllLessonsDeleted = "Du hast die Lerntexte zu diesem Themengerüst gelöscht.";

        public const string RetryFailed = "Der Lerntext ließ sich gerade nicht neu starten.";

        public static readonly IReadOnlyDictionary<LessonStatus, string> Lessons = new Dictionary<LessonStatus, string>
        {
            [LessonStatus.Waiting] = "Kommt noch dran",
            [LessonStatus.WaitingForQuota] = "Wartet auf dein nächstes Tageskontingent",
            [LessonStatus.WaitingForAi] = "Wartet, die KI ist gerade nicht verfügbar",
            [LessonStatus.Writing] = "Lerntext wird geschrieben …",
            [LessonStatus.Questions] = "Fragen werden erstellt …",
            [LessonStatus.Ready] = "Fertig",
            [LessonStatus.Failed] = "Hat nicht geklappt",
        };
    }
}

public sealed record FeedbackText(string Title, string Body);

// How a session ended. Which numbers lead to which state is up to the result data, not to the texts.
public enum SessionResult
{
    AllRight,
    VeryGood,
    Good,
    Mixed,
    ManyMistakes,
    Cancelled,
    OnlyCards,
    NoQuestions,
}

// One line with one link in it
public sealed record HelpWay(string Before, string Link, string Address, string After = "")
{
    public bool IsPage => Address.StartsWith("https://", StringComparison.Ordinal);
}