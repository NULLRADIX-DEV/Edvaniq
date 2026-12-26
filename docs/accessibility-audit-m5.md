# Barrierefreiheit vor dem Pilot: Bestandsaufnahme zu M5

Mit M5 kamen „Dein Start“, die Einschätzung des Vorwissens, der Kurztest und das Themengerüst dazu, außerdem lassen sich Lernziele jetzt bearbeiten und löschen. Hier steht, was an diesen Ansichten geprüft ist, welcher Mangel noch offen ist und wie man die Prüfung mit einem Screenreader macht. Was die früheren Ansichten erfüllen, halten die Protokolle zu [M2](accessibility-audit-m2.md), [M3](accessibility-audit-m3.md) und [M4](accessibility-audit-m4.md) fest, die Regeln für neue Ansichten stehen in [`accessibility.md`](accessibility.md).

Stand: 26.12.2026, mit dem Pull Request, der diese Datei angelegt hat. Geprüft wurde mit Chromium gegen einen Web-Host mit festen Antworten. Ein echter Screenreader lief dabei nicht.

## Was geprüft ist

Die Tabelle trennt, was ein Test in jedem Pull Request hält, von dem, was nur einmal für dieses Protokoll gemessen wurde. Das einmal Gemessene kann sich mit der nächsten Änderung ändern, ohne dass die CI rot wird.

| Prüfung | Was gilt | Gehalten von |
|---|---|---|
| Tastatur | Jeder Ablauf geht ohne Maus | den Tests der Ansichten |
| Kontrast und Beschriftungen | axe-core findet keinen Verstoß gegen WCAG 2.2 A und AA | den Tests der Ansichten |
| Schmaler Bildschirm | Bei 320 px scrollt die Seite nicht seitwärts | den Tests der Ansichten |
| Fokus | Tab erreicht bei 375 px jedes Bedienelement in der Reihenfolge der Seite, und der Fokusrahmen ist zu sehen | einmal gemessen, beim Themengerüst auch vom Test |
| Überschriften | Die Ebenen folgen aufeinander, ohne eine auszulassen | einmal gemessen |
| Großer Text | Mit doppelter Schriftgröße passt die Seite bei 375 px und 1280 px | einmal gemessen |
| Textabstände | Mit den größeren Abständen aus WCAG 1.4.12 ist kein Text abgeschnitten | einmal gemessen |
| Reduzierte Bewegung | Mit der Einstellung des Systems bewegt sich nichts | einmal gemessen |

Für die Prüfung „Screenreader“ ist gelesen, was der Browser an einen Screenreader weitergibt: der Accessibility-Baum, die Reihenfolge der Tabstopps, jede Änderung einer Live-Region und der Ort des Fokus nach jeder Aktion. Das geschah in den Ansichten der Tabelle unten, in allen Zuständen aus `CoreViewTests` und beim Wechsel zwischen den Seiten.

| Ansicht | Adresse | Geprüfte Zustände | Abläufe |
|---|---|---|---|
| Dein Start | `/lernziele/{id}/start` | Material fehlt, Analyse läuft, Themen einschätzen, Kurztest, Session bereit | `GoalStartPageTests` |
| Vorwissen einschätzen | `/lernziele/{id}/einschaetzung` | viele Themen, davon eines schon beantwortet | `SelfAssessmentPageTests` |
| Kurztest | `/lernziele/{id}/kurztest` | Frage, ausgelassene Frage, Antworten am Ende | `PlacementTestPageTests` |
| Themengerüst | `/lernziele/{id}/themengeruest` | Vorschlag, Thema beim Umbenennen, Lerntexte | `OutlinePageTests` |
| Lernziel bearbeiten und löschen | `/lernziele/{id}/bearbeiten` | Formular, Frage vor dem Löschen | `GoalEditPageTests`, `GoalDeletionPageTests` |

Auf „Dein Start“ behält der Knopf den Fokus, wenn der nächste Schritt dran ist, und der neue Schritt wird angesagt. Beim Themengerüst nennt jeder Knopf sein Thema.

## Mängel

Die vierzehn Mängel aus dieser Prüfung sind behoben. Offen ist noch, dass Knöpfe im Themenverzeichnis und in der Kartenliste bei jedem Eintrag gleich heißen, das steht im [Protokoll zu M4](accessibility-audit-m4.md#offen).

## Prüfung mit NVDA

Diese Prüfung steht noch aus. Sie dauert geschätzt 20 Minuten und braucht kein Vorwissen, nur einen Windows-Rechner mit Ton, ein Testkonto und einen Text von etwa einer Seite zu einem Schulthema. Die Umgebung muss den Stand dieses Protokolls haben, und die Analyse von Material muss dort laufen.

1. Lade NVDA von [nvaccess.org](https://www.nvaccess.org/download/) und starte die Datei. Wähle im ersten Fenster die temporäre Kopie, dann wird nichts installiert.
2. Öffne das NVDA-Menü mit Einfg+N und darin unter „Werkzeuge“ den Betrachter für die Sprachausgabe. Er schreibt mit, was NVDA sagt.
3. Öffne Edvaniq in Chrome oder Firefox und lege die Maus weg.

Diese vier Befehle reichen:

| Taste | Was sie tut |
|---|---|
| Pfeil runter | liest das Nächste auf der Seite |
| H | springt zur nächsten Überschrift |
| Tab | springt zum nächsten Bedienelement, Enter oder Leertaste löst es aus |
| Strg | bringt NVDA zum Schweigen |

In einem Textfeld tippt H ein H. Escape bringt dich zurück zum Lesen der Seite. Mit Einfg+Q beendest du NVDA.

Geh die Zeilen der Reihe nach durch. Der Wortlaut darf abweichen, der Sinn muss stimmen. Trag „ok“ ein oder, was du stattdessen gehört hast.

| Nr. | Was du tust | Was du hören sollst | Ergebnis |
|---|---|---|---|
| 1 | Anmeldung öffnen, leer abschicken, dann richtig anmelden | den Namen jedes Feldes, die Meldung zu den leeren Feldern, danach die Überschrift der Startseite | |
| 2 | „Neues Lernziel“ anlegen und speichern | je Schritt „Schritt … von …“, am Ende „Dein Start“ und „Als Nächstes: Material hinzufügen“ | |
| 3 | Text einfügen, Bestätigung ankreuzen, „Themen erkennen“ | dass der Text analysiert wird, ohne dass du etwas drückst | |
| 4 | Während der Analyse: „Lernziele“ öffnen, das Lernziel bearbeiten, Namen ändern, speichern | „Deine Änderungen sind gespeichert.“ | |
| 5 | Auf derselben Seite „Lernziel löschen“, dann „Abbrechen“ | die Frage mit dem Namen des Lernziels und was gelöscht wird, danach wieder den Knopf „Lernziel löschen“ | |
| 6 | Zurück zu „Dein Start“, „Themen einschätzen“, zwei Themen mit den Pfeiltasten bewerten, speichern | je Thema seinen Namen, je Stufe Zahl und Bedeutung, etwa „3, teilweise verstanden“ | |
| 7 | Kurztest starten, eine Frage beantworten, eine auslassen, abschließen | die Frage, sobald sie erscheint, „Frage … von …“ und am Ende „Geschafft, das war der Kurztest.“ | |
| 8 | „Jetzt lernen“, Zusammenfassung lesen, eine Frage beantworten | den Schritt, die Zusammenfassung und nach dem Prüfen, ob die Antwort stimmt | |
| 9 | Session abbrechen und bestätigen | die Frage vor dem Abbruch und danach das Ergebnis | |
| 10 | „Karten“ öffnen, eine Karte lernen und umdrehen | die Vorderseite, nach dem Umdrehen die Rückseite | |
| 11 | Neues Lernziel ohne Material, „Themengerüst vorschlagen lassen“, ein Thema entfernen und zurückholen | dass das Themengerüst erstellt wird und dann da ist, „… ist entfernt.“ und „… ist wieder da.“ | |

Geprüft am: ______ von: ______ mit NVDA ______ und Browser ______

## Weitere offene Prüfungen

Auch diese braucht ein Mensch mit dem echten Gerät. Die Zeilen 1, 7 und 8 der Tabelle oben genügen dafür.

| Gerät | Was du tust | Ergebnis |
|---|---|---|
| iPhone, Safari | VoiceOver in den Einstellungen unter „Bedienungshilfen“ einschalten, durch Wischen nach rechts weiterlesen, mit Doppeltippen auslösen. | |
| Android, Chrome | TalkBack in den Einstellungen unter „Bedienungshilfen“ einschalten, Bedienung wie auf dem iPhone | |
| Handy, größte Schrift des Systems | „Dein Start“, Kurztest und Lernsession öffnen, nichts darf abgeschnitten sein | |
| Firefox und Safari am Rechner | dieselben Ansichten nur mit der Tastatur bedienen | |

## Nachprüfen

Die Browsertests brauchen Chromium für Playwright:

```bash
dotnet test --project tests/Clients/Edvaniq.Web.AccessibilityTests --filter-class "*GoalStartPageTests" --filter-class "*SelfAssessmentPageTests" --filter-class "*PlacementTestPageTests" --filter-class "*OutlinePageTests" --filter-class "*GoalEditPageTests" --filter-class "*GoalDeletionPageTests"
```
