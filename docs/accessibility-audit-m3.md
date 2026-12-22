# Barrierefreiheit der Kernansichten aus M3: Prüfprotokoll

Mit diesen Ansichten lernt man: Home, Wochenplan, Zusammenfassung, Quiz, Lernsession und Abschluss. Hier steht, was an ihnen geprüft ist, welcher Test es hält und was noch fehlt. Weil die Tests in jedem Pull Request laufen, gilt das Protokoll so lange, wie die CI grün ist. Konto, Material und Themen stehen im [Protokoll zu M2](accessibility-audit-m2.md), die Regeln für neue Ansichten in [`accessibility.md`](accessibility.md).

Stand: 22.12.2026, mit dem Pull Request, der diese Datei angelegt hat. Geprüft wurde mit Chromium gegen einen Web-Host mit festen Antworten.

## Was geprüft ist

`CoreViewTests` öffnet jede Ansicht in den Zuständen der Tabelle darunter und prüft dort alles aus dieser Liste.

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
| Home | `/` | Plan mit Blöcken | `TodayPlanPageTests`, `LearnNowPageTests`, `FocusTests` |
| Wochenplan | `/plan` | Woche mit Blöcken | `WeekPlanPageTests`, `FocusTests` |
| Zusammenfassung | `/themen/{id}/zusammenfassung` | Text mit Codeblock und geöffneter Quelle | `SummaryPageTests`, `CodeBlockPageTests`, `CoreViewTests` |
| Quiz | `/themen/{id}/ueben` | Frage, beantwortete Frage | `QuizPageTests`, `SourcePageTests`, `CoreViewTests` |
| Lernsession | `/lernen/{id}` | Zusammenfassung, Frage, beantwortete Frage, Frage vor dem Abbruch | `SessionRunnerPageTests`, `SessionResumePageTests`, `NewTopicUnitPageTests`, `BlockQuizPageTests`, `CoreViewTests` |
| Abschluss | `/lernen/{id}` | Ergebnis nach einem Abbruch | `SessionRunnerPageTests`, `CoreViewTests` |

## Was die Prüfung geändert hat

„Erneut versuchen“ verschwand, solange der Versuch lief, und der Fokus sprang auf die Überschrift der Seite. Jetzt bleibt der Knopf in Zusammenfassung, Quiz, Quelle, Lernsession und Abschluss stehen und behält den Fokus, auch wenn der Versuch wieder scheitert. Klappt er, geht der Fokus zum neuen Inhalt oder auf die Überschrift. In der Lernsession ist das die Überschrift des Schritts, nicht mehr die der ganzen Seite.

Lässt sich das Dokument einer Quelle nicht laden, sagt ein Screenreader das jetzt an. Hat eine Zusammenfassung mehrere Quellen, hört man den Fehler nur einmal.

Auf Home brechen Art und Dauer eines Blocks um. Vorher war die Seite auf dem Handy mit doppelter Schriftgröße zu breit.

## Offen

Zwei Stellen in der Lernsession verhalten sich noch wie vorher: Beim Laden des Quiz und beim Laden der Checkfragen verschwindet „Erneut versuchen“ während des Versuchs, und der Fokus geht auf eine Überschrift oder die Zeile mit dem Schritt. Sie folgen in einem eigenen Pull Request (#425).

Diese Prüfungen braucht ein Mensch, kein Test ersetzt sie:

- ein Durchgang durch eine ganze Lernsession mit einem echten Screenreader
- die Bedienung auf echten Handys und Tablets, auch mit vergrößerter Schrift des Systems
- andere Browser als Chromium

## Nachprüfen

Die Browsertests brauchen Chromium für Playwright:

```bash
dotnet test --project tests/Clients/Edvaniq.Web.AccessibilityTests --filter-class "*CoreViewTests" --filter-class "*FocusTests"
```
