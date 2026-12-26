# Barrierefreiheit der Ansichten aus M4: Prüfprotokoll

Mit M4 kamen Karten, Wiederholung und Melden dazu. Hier steht, was am Karten-Editor, beim Lernen mit Karten, an der Wiederholung in der Lernsession, am Wissensbaum, am Fortschritt der Analyse, an Formeln, an der Startseite, an Home und am Melde-Dialog geprüft ist und welcher Test es hält. Weil die Tests in jedem Pull Request laufen, gilt das Protokoll so lange, wie die CI grün ist. Die früheren Ansichten stehen in den Protokollen zu [M2](accessibility-audit-m2.md) und [M3](accessibility-audit-m3.md), die Regeln für neue Ansichten in [`accessibility.md`](accessibility.md).

Stand: 26.12.2026, mit dem Pull Request, der diese Datei angelegt hat. Geprüft wurde mit Chromium gegen einen Web-Host mit festen Antworten.

## Was geprüft ist

`CoreViewTests` öffnet jede Ansicht in den Zuständen der Tabelle darunter und prüft dort alles aus dieser Liste. Die Startseite ohne Login prüfen `ReflowTests`, `ShellScanTests`, `ReducedMotionTests` und `StartPageTests` mit denselben Regeln, den Dialog nach einer Prüfung `ExamOverPageTests`.

| Prüfung | Was gilt |
|---|---|
| Tastatur | Tab erreicht jedes Bedienelement in der Reihenfolge der Seite, und der Fokusrahmen ist zu sehen |
| Kontrast und Beschriftungen | axe-core findet bei 375 px und 1280 px keinen Verstoß gegen WCAG 2.2 A und AA |
| Überschriften | Die Ebenen folgen aufeinander, ohne eine auszulassen |
| Reduzierte Bewegung | Mit der Einstellung des Systems bewegt sich nichts |
| Schmaler Bildschirm | Bei 320 px scrollt die Seite nicht seitwärts, und kein Text ist abgeschnitten |
| Großer Text | Dasselbe gilt mit doppelter Schriftgröße bei 375 px und 1280 px |

Die Abläufe von einem Zustand zum nächsten haben eigene Tests. Die meisten davon bedienen die Ansicht nur mit der Tastatur.

| Ansicht | Adresse | Geprüfte Zustände | Abläufe |
|---|---|---|---|
| Karten-Editor | `/karten/neu`, `/karten` | neue Karte, Karte in Bearbeitung, Frage vor dem Löschen | `CardListPageTests` |
| Kartenliste | `/karten` | eingeblendete Karten beendeter Lernziele | `CardListPageTests` |
| Karten lernen | `/karten/lernen` | Karte, umgedrehte Karte, Ende der Runde | `LearnCardsPageTests`, `CardRequestPageTests`, `CoreViewTests` |
| Wiederholung | `/lernen/{id}` | Karte, umgedrehte Karte, Frage, Abschluss der Wiederholung | `SessionRunnerPageTests`, `WithoutCardsPageTests` |
| Wissensbaum | `/themen/verzeichnis` | offenes Thema mit Begriffen, Quellen und Lernstand, Thema beim Umbenennen | `TopicDirectoryPageTests`, `FocusTests` |
| Themenseite | `/themen` | mehrere Analysen zugleich, eine wartet auf die KI | `TopicsPageTests` |
| Formeln | in Quiz und Zusammenfassung | Frage und Optionen mit Formeln, Zusammenfassung mit einer Formel, die breiter ist als der Bildschirm | `FormulaPageTests` |
| Startseite | `/` ohne Login | Seite, geöffnete Fragen | `StartPageTests`, `KeyboardTests` |
| Home | `/` mit Login | Plan mit fälligen Karten und Schwächen, Plan ohne abrufbare Karten, Dialog nach einer Prüfung | `ExamOverPageTests`, `StartPageTests`, `DueCardsPageTests`, `WeaknessListPageTests`, `TodayPlanPageTests`, `LearnNowPageTests` |
| Melde-Dialog | in Quiz, Zusammenfassung und Karten | offener Dialog an Frage, Zusammenfassung und Karte | `ReportPageTests`, `CardListPageTests`, `CoreViewTests` |

Die Zeichnung neben dem Text bewegt sich per Skript, das sieht die Prüfung der reduzierten Bewegung nicht. `ThreadPageTests` prüft deshalb eigens, dass jede Form dann sofort steht.

Die Namen der Bedienelemente und die Stellen, an denen ein Screenreader Meldungen ansagt, sind zusätzlich im Code durchgesehen.

## Was die Prüfung geändert hat

Der Melde-Dialog und die Frage vor dem Löschen einer Karte ließen sich nur über „Abbrechen“ schließen. Jetzt schließt sie auch Escape, und der Fokus geht zurück auf den Knopf, der sie geöffnet hat. In einem Quiz oder einer Lernsession geht dabei nichts anderes mit zu, und eine gewählte Antwort bleibt stehen. Läuft das Melden oder Löschen schon, tut Escape nichts.

Eine Karte in Bearbeitung schließt Escape weiterhin nicht, sonst wäre der getippte Text mit einem Tastendruck weg. Der Weg hinaus ist „Abbrechen“.

## Offen

Knöpfe wie „Umbenennen“ im Wissensbaum und „Karte bearbeiten“ in der Kartenliste heißen bei jedem offenen Eintrag gleich. In der Knopfliste eines Screenreaders ist so nicht zu erkennen, wozu sie gehören. Beim Lesen der Seite gibt die Überschrift davor den Bezug ([#1403](https://github.com/NULLRADIX-DEV/Edvaniq/issues/1403)).

Diese Prüfungen braucht ein Mensch, kein Test ersetzt sie:

- ein Durchgang durch Karten, Wiederholung und Wissensbaum mit einem echten Screenreader
- die Bedienung auf echten Handys und Tablets, auch mit vergrößerter Schrift des Systems
- andere Browser als Chromium

## Nachprüfen

Die Browsertests brauchen Chromium für Playwright:

```bash
dotnet test --project tests/Clients/Edvaniq.Web.AccessibilityTests --filter-class "*CoreViewTests" --filter-class "*StartPageTests"
```