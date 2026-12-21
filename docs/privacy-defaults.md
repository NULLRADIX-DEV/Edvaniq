# Sichere Voreinstellungen: Prüfprotokoll

Edvaniq richtet sich auch an Minderjährige. Deshalb gelten ab Werk vier Zusagen: kein Tracking, nur technisch nötige Cookies, keine Felder für Klarnamen, Schule oder Gesundheit und keine Seite, die Daten eines Nutzers ohne Anmeldung zeigt. Hier steht für jede Zusage, welcher Test sie hält. Weil die Tests in jedem Pull Request laufen, gilt das Protokoll so lange, wie die CI grün ist. Was Edvaniq bewusst nicht tut, steht in [`spec/non-goals.md`](spec/non-goals.md).

Stand: 21.12.2026, mit dem Pull Request, der diese Datei angelegt hat. Was sich seitdem geändert hat, zeigt die Git-Historie der genannten Tests.

## Keine Anfragen an Drittanbieter

Der Browser spricht nur mit dem Web-Host. Es gibt keine Analyse- oder Werbedienste, und Schriften und Skripte liegen im Repo. `ThirdPartyTests` lädt jede öffentliche Seite und mehrere Seiten nach dem Login in Chromium und schlägt fehl, sobald eine Anfrage an einen anderen Host geht. `ContentSecurityPolicyTests` prüft, dass die Shell dem Browser gar nicht erst erlaubt, fremde Hosts anzusprechen.

## Nur technisch nötige Cookies

Es gibt genau zwei Cookies: eines hält die Anmeldung, eines schützt Formulare davor, dass eine fremde Seite sie abschickt. Beide sind für Skripte unlesbar, gehen nur über HTTPS, nur an Edvaniq selbst und enden mit dem Browser. Das Sitzungs-Cookie verschwindet beim Abmelden.

`CookiePageTests` läuft im Browser einmal als Besucher über alle öffentlichen Seiten und einmal angemeldet über die Seiten der App. Danach darf kein anderes Cookie im Browser liegen, und beide müssen die Eigenschaften oben haben. Eine Gegenprobe setzt ein fremdes Cookie und erwartet, dass der Test es meldet. Dass die App nichts im Speicher des Browsers ablegt, hält `ClientStorageTests` fest.

## Keine Felder für Klarnamen, Schule oder Gesundheit

Kein Formular fragt nach Vor- oder Nachname, Schule, vollem Geburtsdatum oder Gesundheit. Das Geburtsjahr bleibt erlaubt. `ClientPersonalFieldsTests` durchsucht die Ansichten aller Clients nach solchen Feldern, nach den passenden `autocomplete`-Werten und nach Beschriftungen in diesem Sinn. Die Felder für Lernziele und Themen, in die man frei schreibt, tragen einen Hinweis, dort nichts Persönliches einzutragen.

## Keine öffentlichen Profile

Daten eines Nutzers gibt es nur mit seiner Anmeldung, und es gibt keine Seite über einen anderen Nutzer. Drei Tests halten das fest:

- `ClientPagesTests` verlangt für jede Seite der App eine Anmeldung. Seiten ohne Anmeldung stehen mit Grund in einer Liste im Test, eine neue offene Seite macht ihn rot.
- `PrivateRouteTests` macht dasselbe für die Routen, über die der Browser Daten holt. Außerdem ruft er jede geschützte Route ohne Anmeldung und mit einer Gast-Sitzung auf: Beide Male muss der Web-Host ablehnen, und hinter ihm darf keine Anfrage ankommen.
- `CookiePageTests` prüft, dass eine Seite ohne Anmeldung keine Daten eines Nutzers abfragt.

Hinter dem Web-Host prüft das Gateway jedes Token selbst, und jeder Service sieht nur die Daten des Nutzers aus dem Token ([`architecture.md`](architecture.md), „Clients“ und „Service-Regeln“).

## Nachprüfen

Die Browsertests brauchen Chromium für Playwright, die übrigen nur das SDK:

```bash
dotnet test --project tests/Clients/Edvaniq.Web.AccessibilityTests --filter-class "*ThirdPartyTests" --filter-class "*CookiePageTests" --filter-class "*ContentSecurityPolicyTests"
dotnet test --project tests/Clients/Edvaniq.Web.IntegrationTests --filter-class "*PrivateRouteTests"
dotnet test --project tests/Edvaniq.ArchitectureTests --filter-class "*ClientPersonalFieldsTests" --filter-class "*ClientPagesTests" --filter-class "*ClientStorageTests"
```
