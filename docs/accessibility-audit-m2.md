# Barrierefreiheit der Ansichten aus M2: Prüfprotokoll

M2 hat die Ansichten gebracht, mit denen jeder Nutzer anfängt: Konto, Rechtstexte, Lernziele, Material und Themen. Hier steht, was an ihnen geprüft ist und welcher Test es hält. Weil die Tests in jedem Pull Request laufen, gilt das Protokoll so lange, wie die CI grün ist. Was eine neue Ansicht erfüllen muss, steht in [`accessibility.md`](accessibility.md).

Stand: 22.12.2026, mit dem Pull Request, der diese Datei angelegt hat. Geprüft wurde mit Chromium gegen einen Web-Host mit festen Antworten.

## Was geprüft ist

Jede Zeile gilt für alle Ansichten der Tabelle darunter, wenn dort nichts anderes steht.

| Prüfung | Was gilt | Test |
|---|---|---|
| Tastatur | Tab erreicht jedes Bedienelement in der Reihenfolge der Seite, und der Fokusrahmen ist zu sehen | `ReflowTests` |
| Kontrast und Beschriftungen | axe-core findet bei 375 px und 1280 px keinen Verstoß gegen WCAG 2.2 A und AA | `ShellScanTests`, `ContrastTests` |
| Reduzierte Bewegung | Mit der Einstellung des Systems bewegt sich nichts | `ReducedMotionTests` |
| Schmaler Bildschirm | Bei 320 px scrollt die Seite nicht seitwärts, und kein Text ist abgeschnitten | `ReflowTests` |
| Großer Text | Dasselbe gilt mit doppelter Schriftgröße bei 375 px und 1280 px, nur das Formular für Material ist bei 375 px [zu breit](accessibility-audit-m5.md#kontrast-und-bewegung-570) | `ReflowTests` |

Die Zustände, die man erst herbeiführt, haben eigene Tests. Sie bedienen die Ansicht mit der Tastatur oder prüfen, wohin der Fokus geht.

| Ansicht | Adresse | Abläufe und Zustände |
|---|---|---|
| Registrierung | `/registrieren` | `RegistrationPageTests`, `FocusTests` |
| Adresse bestätigen | `/konto/bestaetigen` | `RegistrationPageTests`, `FocusTests` |
| Anmeldung | `/login` | `LoginPageTests`, `FocusTests` |
| Passwort vergessen und neu setzen | `/konto/passwort-vergessen`, `/konto/passwort-neu` | `PasswordResetPageTests`, `FocusTests` |
| Rechtstexte | `/nutzungsbedingungen`, `/datenschutz`, `/open-source` | keine, die Seiten ändern sich nicht |
| Assistent für Lernziele | `/lernziele/neu` | `GoalWizardPageTests` |
| Übersicht der Lernziele | `/lernziele` | `GoalListPageTests`, `FocusTests` |
| Upload und Materialliste | `/themen` | `TopicsPageTests`, `GoalMaterialPageTests`, `MaterialDeletionPageTests`, `FocusTests` |
| Themenverzeichnis | `/themen/verzeichnis` | `TopicDirectoryPageTests`, `GoalMaterialPageTests`, `FocusTests` |
| Lernzeit und Passwort ändern | `/einstellungen` | `SettingsPageTests`, `FocusTests` |

## Was die Prüfung geändert hat

Verschwand das Element mit dem Fokus, etwa nach dem Absenden der Registrierung oder nach „Erneut versuchen“, stand der Fokus vorher nirgends. Jetzt geht er auf die Überschrift der Seite. „Erneut versuchen“ bleibt stehen, solange der Versuch läuft, sagt das auch und nimmt keinen zweiten Klick an.

Ein leeres Feld bei der Anmeldung, fehlender Text, eine fehlende Datei und die fehlende Bestätigung beim Material sind jetzt am Feld markiert, und der Fokus geht dorthin. Eine Meldung steht dann nicht zusätzlich in einer Live-Region, sonst läse ein Screenreader sie zweimal vor.

Lange Wörter und Namen brechen um, statt die Seite breiter zu machen oder abgeschnitten zu werden. Vor dem Namen im Menü hören Screenreader „Angemeldet als“.

## Offen

Diese Prüfungen braucht ein Mensch, kein Test ersetzt sie:

- ein Durchgang durch alle Ansichten mit einem echten Screenreader
- die Bedienung auf echten Handys und Tablets, auch mit vergrößerter Schrift des Systems
- andere Browser als Chromium

## Nachprüfen

Die Browsertests brauchen Chromium für Playwright:

```bash
dotnet test --project tests/Clients/Edvaniq.Web.AccessibilityTests --filter-class "*ReflowTests" --filter-class "*FocusTests" --filter-class "*ShellScanTests" --filter-class "*ReducedMotionTests"
```
