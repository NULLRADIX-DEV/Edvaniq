# Token-Vertrag

Jeder Service erkennt den Aufrufer allein am Token. Damit Identity wachsen kann, ohne dass ein Service sich ändert, ist hier festgehalten, was ein Token von Identity enthält und wie man es bekommt. Woher ein Service die Schlüssel holt und was er prüft, steht in der [Architektur](architecture.md#tokens) und unter [Token-Prüfung](service-internals.md#token-prüfung).

**Kompatibel zu M2:** Der Vollausbau von Identity (#244) stellt Tokens genau dieser Form aus. Neue Claims dürfen hinzukommen, die hier genannten bleiben mit derselben Bedeutung. Kein Service darf sich auf einen Claim verlassen, der hier nicht steht.

## Inhalt

Ein Token ist ein JWT mit dem Typ `at+jwt` nach RFC 9068, signiert mit ES256. Den Schlüssel kennt nur Identity, den öffentlichen Teil findet ein Service über das Discovery-Dokument unter `/.well-known/openid-configuration`. Der Header nennt mit `kid` den Schlüssel, er bleibt über Neustarts und Deploys gleich.

| Claim | Inhalt |
|---|---|
| `iss` | Aussteller, auf dem Server die Adresse der App, lokal der Wert aus dem AppHost |
| `aud` | `edvaniq-api`, für alle Services gleich, beim Token eines internen Clients `edvaniq-internal` ([Interne Tokens](#interne-tokens)) |
| `sub` | beim Login die ID des Kontos, eine GUID wie `3f2b9c1e-8d4a-4e0f-9b6a-2c7d1e5f4a10`, beim Client-Token die Client-ID |
| `client_id` | der Client, der das Token geholt hat: `web` oder `content` |
| `jti` | eine eigene ID je Token |
| `iat`, `nbf`, `exp` | ausgestellt, gültig ab, gültig bis |
| `test_double` | nur beim Login eines Teamkontos für automatische Tests: `true`. Sonst fehlt der Claim ([Teamkonto für Tests](#teamkonto-für-tests)). |

Name, Mail-Adresse oder andere Angaben zur Person stehen nie im Token. Ein Service, der den Nutzer braucht, nimmt `sub` als `OwnerId`. Die Konto-ID ändert sich nie, auch nicht, wenn ein Konto ein neues Passwort bekommt.

## Gültigkeit

Das Token eines Logins gilt eine Stunde, ein Client-Token fünf Minuten (`Tokens:UserLifetime` und `Tokens:Lifetime` in der `appsettings.json` von Identity). Einen Refresh-Token gibt es noch nicht. Läuft das Token eines Nutzers ab, meldet er sich neu an. Kommt später ein Refresh-Token dazu, ändert sich am Access-Token nichts.

Wird ein Konto gelöscht, gilt sein Token nicht bis zum Ablauf weiter. Löscht der Nutzer es selbst in der Web-App, enden alle seine Anmeldungen dort sofort, auch auf anderen Geräten ([Eigenes Konto löschen](#eigenes-konto-löschen)). Jeder Service mit Nutzerdaten merkt sich den gelöschten Nutzer, sobald `UserDeleted` bei ihm ankommt ([Nutzer löschen](service-internals.md#nutzer-löschen)), und lehnt danach jede Anfrage mit einem Token dieses Kontos mit 401 ab, wie bei einem ungültigen Token. Das Gateway prüft das nicht selbst, es reicht die 401 des Service unverändert weiter, und jede Route für Nutzer endet bei einem solchen Service. Der Web-Host beendet die Anmeldung, sobald das Backend das Token des Nutzers mit 401 ablehnt, so wie bei einem Logout. Tokens anderer Konten bleiben gültig.

Zwischen dem Löschen und der Ablehnung liegt höchstens eine Minute, solange Broker und Services laufen. Identity legt `UserDeleted` im selben Speichern wie die Löschung in die Outbox, der Dispatcher sendet jede Sekunde, und der Service speichert den gelöschten Nutzer zusammen mit dem Entfernen seiner Daten. Das dauert Sekunden, die Minute lässt Platz für eine erneute Zustellung. Ist der Broker länger weg, endet das Token spätestens mit seinem Ablauf. Belegt ist das mit `TokenOfADeletedAccount_IsRejectedEverywhere_WithinAMinute` in `Edvaniq.EventFlowTests`. Kann ein Service seine Datenbank nicht fragen, antwortet er mit einem Fehler, nie mit 401.

## Schlüssel tauschen

Der Signierschlüssel liegt nur in der Betriebsumgebung (`Tokens__SigningKey`), nie im Repo oder Image, und steht nie im Log. Solange er gleich bleibt, gelten ausgestellte Tokens über Neustarts und Deploys weiter, auch der `kid` bleibt gleich.

Neben dem Signierschlüssel kann Identity einen zweiten Schlüssel veröffentlichen (`Tokens__PreviousSigningKey`). Damit signiert es nie, aber Services nehmen Tokens beider Schlüssel an. Services halten das Key-Set im Speicher. Damit ein Wechsel überall sicher ankommt, starten deshalb alle neu, die Tokens prüfen:

`gateway`, `planning-api`, `content-api`, `knowledge-api`, `assessment-api`, `learningengine-api` und `flashcards-api` prüfen Tokens.

Ein geplanter Wechsel meldet niemanden ab:

1. Einen neuen P-256-Schlüssel als PKCS#8 in Base64 erzeugen und als `Tokens__PreviousSigningKey` eintragen, der bisherige bleibt `Tokens__SigningKey`. Erst Identity neu starten, dann die Prozesse aus der Liste. Jetzt kennen alle den neuen Schlüssel, signiert wird noch mit dem alten.
2. Die beiden Werte tauschen und Identity neu starten. Ab jetzt signiert der neue Schlüssel, Tokens des alten gelten weiter.
3. Frühestens nach 65 Minuten `Tokens__PreviousSigningKey` entfernen und Identity neu starten. So lange kann ein Nutzer-Token noch gelten: eine Stunde und fünf Minuten Toleranz für abweichende Uhren.

Muss der alte Schlüssel sofort ungültig werden, gibt es keinen Übergang. Der neue Schlüssel wird `Tokens__SigningKey`, `Tokens__PreviousSigningKey` bleibt leer. Identity startet neu, direkt danach die Prozesse aus der Liste und zusätzlich `web` und `content-worker`. Diese beiden prüfen nichts, halten aber ein eigenes Token bis zu vier Minuten im Speicher. Abgeschlossen ist der Wechsel erst, wenn alle neu gestartet sind. Danach melden sich alle Nutzer neu an. Genauso geht es, wenn der Schlüssel verloren ist.

Identity startet nicht, wenn einer der beiden Schlüssel ungültig ist oder beide gleich sind. Den Ablauf belegen die `KeyChangeTests` von Identity, und `KeyChangeListTests` hält die Liste der Prozesse aktuell.

## Token holen

Beide Wege laufen über `POST /connect/token` mit einem Formular (`application/x-www-form-urlencoded`) nach RFC 6749. Das Gateway leitet den Endpunkt als `POST /identity/connect/token` weiter, der Browser erreicht ihn nie. Jede Anfrage trägt `client_id` und `client_secret` des Clients.

Der Login eines Kontos nutzt den Password-Grant: `grant_type=password` mit `username` und `password`. Erlaubt ist er nur einem Client, der in der Konfiguration `AllowPassword` hat, heute nur dem Web-Host `web`. Der Web-Host fragt ihn für den Login in der Web-Shell an und behält das Token bei sich, der Browser bekommt es nie zu sehen ([Architektur](architecture.md#tokens)). Ein Teamkonto meldet sich mit seinem Namen an, ein Nutzerkonto mit seiner E-Mail-Adresse. Enthält `username` ein `@`, gilt er als Adresse, ein Name hat nie eins (siehe [Kontoarten](#kontoarten)). Groß- und Kleinschreibung und Leerzeichen am Rand zählen bei beiden nicht, „Ben“ und „ben“ sind dasselbe Konto. Ein Client-Token holt der Web-Host mit `grant_type=client_credentials`.

Eine erfolgreiche Antwort ist `200` mit `access_token`, `token_type` (`Bearer`) und `expires_in` in Sekunden. Keine Antwort darf in einen Cache, deshalb steht in jeder `Cache-Control: no-store`.

| Antwort | `error` | Bedeutung |
|---|---|---|
| 400 | `invalid_request` | kein Formular, oder Name bzw. Passwort fehlen |
| 400 | `unsupported_grant_type` | ein anderer Grant als die beiden oben |
| 400 | `invalid_client` | Client unbekannt oder Secret falsch |
| 400 | `unauthorized_client` | der Client darf keinen Login anfragen |
| 400 | `invalid_grant` | Name, Adresse oder Passwort falsch. Ob es das Konto gibt, sagt die Antwort nicht. |
| 400 | `invalid_grant` mit `reason` | das Passwort stimmt, aber das Konto darf sich noch nicht anmelden: `unconfirmed` (Adresse nicht bestätigt) oder `awaiting_approval` (wartet auf die Freigabe). Nur mit dem richtigen Passwort kommt `reason` mit, sonst wüsste jeder, dass es die Adresse gibt. |
| 429 | `locked` | die Anmeldung ist nach zu vielen Fehlversuchen gesperrt, auch mit dem richtigen Passwort, `Retry-After` nennt die Wartezeit in Sekunden |

Der Browser meldet sich über den Web-Host an: `POST /session/login` mit `{"name": "…", "password": "…"}`, wobei `name` ein Teamname oder eine E-Mail-Adresse ist. Der Web-Host übersetzt die Antwort von Identity in ein Problem mit einem `code`, den Satz für den Nutzer trägt `title`:

| Antwort | `code` | Bedeutung |
|---|---|---|
| 204 | | angemeldet, das Token liegt verschlüsselt im Sitzungs-Cookie |
| 400 | | Name oder Passwort fehlen |
| 401 | `invalid_credentials` | Anmeldename oder Passwort falsch, gleich für eine unbekannte Adresse |
| 403 | `unconfirmed` | Adresse noch nicht bestätigt, nur nach dem richtigen Passwort |
| 403 | `awaiting_approval` | das Konto wartet auf die Freigabe, nur nach dem richtigen Passwort |
| 429 | `locked` | die Anmeldung ist gesperrt, `Retry-After` nennt die Wartezeit. Die Grenze des Web-Hosts je Client-Adresse antwortet ebenfalls mit 429 und `Retry-After`, ohne `code`. |
| 502 | | Identity hat keine brauchbare Antwort gegeben |

Nach 5 Fehlversuchen innerhalb von 15 Minuten sperrt Identity die Anmeldung für 15 Minuten (#252). Gezählt wird je Anmeldename bzw. Adresse, gleich ob es dazu ein Konto gibt, die Sperre verrät also nichts über ein Konto. Während der Sperre scheitert auch das richtige Passwort. Danach geht die Anmeldung von selbst wieder. Eine erfolgreiche Anmeldung setzt den Zähler zurück, ebenso ein neues Passwort über den Link aus der Mail ([Passwort zurücksetzen](#passwort-zurücksetzen)). Die Sperre lebt nur im Speicher von Identity, ein Neustart hebt sie auf.

## Kontoarten

Identity kennt zwei Arten von Konten, für die Token ist das gleich: Beide bekommen dasselbe Token mit ihrer Konto-ID als `sub`, mit denselben Claims, und kein Service merkt einen Unterschied.

- **Nutzerkonto:** meldet sich mit seiner E-Mail-Adresse an. Dazu kommen Pseudonym und Geburtsjahr. Adresse, Pseudonym und Geburtsjahr bleiben in Identity, nur das Pseudonym bekommt der Nutzer selbst als Anzeigenamen ([Eigenes Profil](#eigenes-profil)). Keins davon steht im Token oder im Log, auch nicht in der Sperre für zu viele Versuche: Die zählt eine Adresse nur über ihren SHA-256-Hash. Ein neues Konto ist erst nutzbar, wenn die Adresse bestätigt und bei Minderjährigen die Freigabe erteilt ist. Registrierung, Bestätigung und Freigabe kommen mit eigenen Issues, bis dahin gibt es keine Nutzerkonten auf dem Server.
- **Teamkonto:** meldet sich mit einem Namen an, wird nur per Befehl angelegt und gelöscht (siehe unten) und ist immer aktiv. Es dient dem Team, dem Smoke-Test nach jedem Deploy und den Konten für automatische Tests.

Teamkonten bleiben neben den Nutzerkonten bestehen und behalten ihre ID, damit gehen auch ihre Daten in den Services nicht verloren. Das ist vorläufig, die Bestätigung durch den Betreiber steht noch aus (#244).

## Interne Tokens

Fragt ein Service einen anderen ohne Nutzer, nimmt er das Token eines eigenen Clients. Das sind `content` und `knowledge`. Der Worker von Content fragt Knowledge, welche IDs die Themen einer Analyse bekommen haben ([Fragenpool](architecture.md#fragenpool)), Planning nach dem Profil eines Lernziels und Flashcards nach den [Karten, die ein Thema schon hat](architecture.md#karten-auf-wunsch). Die APIs von Content und Knowledge fragen Planning nach gelöschten Lernzielen und bestätigen sie dort. Ein Service holt sich das Token mit `AddInternalToken("<client>")` aus `BuildingBlocks.Infrastructure` und hängt es mit `WithInternalToken()` an seinen `HttpClient`. Das Secret steht in `InternalToken:ClientSecret`, ohne startet der Prozess nicht. Ein solcher Client darf nur Client Credentials, keinen Login. Sein Token hat die Audience `edvaniq-internal` statt `edvaniq-api`, deshalb lehnen alle Services und das Gateway es an jedem normalen Endpunkt mit 401 ab. Es gilt nie als Nutzer, auch nicht als einer ohne Daten.

Ein Endpunkt, der ein internes Token annehmen soll, sagt das mit `RequireInternalClient("<client>")` aus `BuildingBlocks.Web`, auch mit mehreren Clients. Er nimmt dann nur ein Token mit der Audience `edvaniq-internal`, bei dem `client_id` und `sub` derselbe genannte Client sind. Das Token eines Nutzers oder eines anderen Clients bekommt dort 401 oder 403. Seine Adresse beginnt mit `/internal/`. Der Web-Host hat dafür keine Route, und das Gateway antwortet auf jeden solchen Pfad mit 404, egal mit welchem Token. Was er herausgibt, legt er selbst fest, ohne Nutzer aus dem Token: Knowledge gibt nur die Themen eines Dokuments heraus, und ein Dokument gehört genau einem Nutzer. Flashcards nennt `content` nur die Vorderseiten der Karten eines Themas, die nicht vom Nutzer geschrieben oder geändert sind, ohne Nutzer und ohne Antworten. Planning nennt `content` und `knowledge` die gelöschten Lernziele aller Nutzer ([Lernziel löschen](decisions/deletion.md#lernziel-löschen)).

Auch Identity fragt andere Services, nämlich ob sie ein Konto gelöscht haben ([Bestätigung](decisions/deletion.md#bestätigung)). Es signiert sein Token mit dem Client `identity` selbst. Unter `Tokens:Clients` steht dieser Client nicht, also kann ihn niemand anfordern.

## Passwörter

Identity speichert ein Passwort nur als Hash, PBKDF2 mit HMAC-SHA256 und eigenem Salt je Konto. Der Hash nennt Verfahren und Rundenzahl, so kann eine spätere Version beides erhöhen und alte Hashes trotzdem prüfen. Ein Passwort hat 12 bis 256 Zeichen. Weder Passwort noch Hash noch Token stehen je im Log, das prüfen die `LoggingTests` von Identity.

## Passwort ändern

Wer angemeldet ist, ändert sein Passwort mit `POST /accounts/password` und dem JSON `{ "currentPassword": "…", "newPassword": "…" }`, bei Teamkonten wie bei Nutzerkonten. Der Endpunkt nimmt nur das Token eines Nutzers. Das Token eines Clients bekommt 403, ein fehlendes oder ungültiges 401. Das Konto steht allein im `sub` des Tokens, die Anfrage nennt nie ein Konto. Identity prüft das Token dafür selbst mit dem öffentlichen Teil seines Signierschlüssels, ohne Anfrage an sich selbst. Dasselbe gilt für das [eigene Profil](#eigenes-profil) und das [Löschen des eigenen Kontos](#eigenes-konto-löschen), alle anderen Endpunkte von Identity sind offen oder nur für interne Tokens.

Das aktuelle Passwort ist immer nötig, ein gestohlenes Token allein reicht nicht. Das neue Passwort folgt denselben Regeln wie bei der Registrierung ([Passwörter](#passwörter)), mit denselben Sätzen. Bei Erfolg antwortet Identity mit 204 und ersetzt den Hash. Sonst antwortet es mit einem Problem, dessen Titel der Satz für den Nutzer ist:

| Status | `code` | Bedeutung |
|---|---|---|
| 400 | `current_password_invalid` | das aktuelle Passwort stimmt nicht oder fehlt, der Hash bleibt, wie er war; ein fehlendes zählt nicht als Fehlversuch |
| 400 | `password_rules` | das neue Passwort ist zu kurz oder zu lang, der Hash bleibt, wie er war |
| 404 | `account_not_found` | das Konto aus dem Token gibt es nicht mehr |
| 429 | `locked` | die Anmeldung des Kontos ist gesperrt, `Retry-After` nennt die Wartezeit |

Ein falsches aktuelles Passwort zählt wie ein falsches Passwort bei der Anmeldung ([Sperre nach Fehlversuchen](#token-holen)), und zwar im selben Zähler: Wer über eine gekaperte Sitzung Passwörter durchprobiert, sperrt damit auch die Anmeldung. Ist sie gesperrt, antwortet der Endpunkt mit 429, ohne das Passwort zu prüfen, auch bei einem richtigen. Eine erfolgreiche Änderung setzt den Zähler nicht zurück. Zusätzlich begrenzt das Gateway den Endpunkt je Konto, der Web-Host leitet ihn nur mit angemeldeter Sitzung und dem Token des Nutzers weiter.

Laufende Sitzungen bleiben gültig, bis ihr Token abläuft ([Gültigkeit](#gültigkeit)). Eine Änderung meldet andere Sitzungen nicht ab, macht aber offene Links zum Zurücksetzen des Passworts ungültig. Weder das alte noch das neue Passwort, noch ein Hash oder ein Token stehen im Log, das prüfen die `LoggingTests` von Identity.

## Eigenes Konto löschen

Ein Nutzer löscht sein Konto mit `POST /accounts/deletion` und dem JSON `{ "currentPassword": "…" }`. Für das Token gilt dasselbe wie beim [Passwort ändern](#passwort-ändern): nur das Token eines Nutzers, das Konto steht allein im `sub`, die Anfrage nennt nie ein Konto. Das Passwort ist die erneute Bestätigung, ein gestohlenes Token allein reicht nicht. Falsche Passwörter zählen im selben Zähler wie bei der Anmeldung.

Bei Erfolg antwortet Identity mit 204. Das Konto ist dann entfernt, samt Adresse, Pseudonym, Geburtsjahr, den Angaben zur Zustimmung, seinen Mails und Links, und im selben Speichern geht `UserDeleted` an alle Services ([Nutzer löschen](service-internals.md#nutzer-löschen)). Rückgängig machen lässt sich das nicht. Gibt es das Konto schon nicht mehr, kommt ebenfalls 204, eine Wiederholung nach einer verlorenen Antwort ist also harmlos. Auch bei mehreren Anfragen gleichzeitig geht das Ereignis nur einmal hinaus. Sonst antwortet Identity mit einem Problem, dessen Titel der Satz für den Nutzer ist, und das Konto bleibt:

| Status | `code` | Bedeutung |
|---|---|---|
| 400 | `current_password_invalid` | das Passwort stimmt nicht oder fehlt; ein fehlendes zählt nicht als Fehlversuch |
| 403 | `team_account` | ein Teamkonto löscht nur der Betreiber ([Konto löschen](#konto-löschen)) |
| 429 | `locked` | die Anmeldung des Kontos ist gesperrt, auch mit dem richtigen Passwort, `Retry-After` nennt die Wartezeit |

Die Web-App ruft `POST /api/identity/accounts/deletion` auf, nur mit angemeldeter Sitzung. Nach dem 204 beendet der Web-Host jede Anmeldung dieses Kontos. Ein Token außerhalb der Web-App lehnen die Services ab, wie unter [Gültigkeit](#gültigkeit) beschrieben.

## Eigenes Profil

Die App zeigt dem angemeldeten Nutzer seinen Anzeigenamen. Den holt sie mit `GET /accounts/me`, Identity antwortet mit `{ "name": "…" }` und sonst nichts: bei einem Nutzerkonto das Pseudonym, bei einem Teamkonto der Name. Für das Token gilt dasselbe wie beim [Passwort ändern](#passwort-ändern): nur das Token eines Nutzers, das Konto steht allein im `sub`, ein gelöschtes Konto bekommt 404 mit `account_not_found`.

Die Antwort trägt `Cache-Control: no-store`. Der Client hält den Namen nur im Speicher, solange die App offen ist, nie im Speicher des Browsers. Andere Nutzer sehen den Namen nirgends.

## Passwort zurücksetzen

Wer sein Passwort vergessen hat, fordert mit `POST /api/identity/accounts/password-resets` und `{"email": "…"}` einen Link an. Die Antwort ist immer `202` mit `{"mailDelayed": …, "notice": "…"}`. `notice` ist ein fester Satz für den Nutzer, der sagt, dass eine Mail unterwegs ist, wenn es ein Konto mit der Adresse gibt. Antwort und Satz sind für jede Adresse gleich, ob es sie gibt, ob sie bestätigt ist oder ob zu oft gefragt wurde. Eine Mail bekommt nur ein Nutzerkonto mit bestätigter Adresse.

Der Link führt auf `/konto/passwort-neu`, gilt ab dem Versand eine Stunde und nur einmal, auch wenn er zweimal gleichzeitig benutzt wird. Ein neuer Link macht ältere ungültig. Die Seite schickt das Token aus dem Fragment mit dem neuen Passwort an `POST /api/identity/accounts/password-resets/complete` mit `{"token": "…", "password": "…"}`. Bei Erfolg antwortet Identity mit `204`, ab dann gilt nur noch das neue Passwort, alle anderen offenen Links des Kontos sind ungültig, und die [Sperre nach Fehlversuchen](#token-holen) ist aufgehoben. Sonst antwortet es mit 400 und einem Problem, dessen Titel der Satz für den Nutzer ist:

| `code` | Bedeutung |
|---|---|
| `password_rules` | das Passwort folgt nicht den Regeln der Registrierung ([Passwörter](#passwörter)), der Link bleibt gültig |
| `token_expired` | der Link ist abgelaufen |
| `token_used` | der Link wurde schon benutzt oder durch einen neueren ersetzt |
| `token_invalid` | den Link gibt es nicht, auch ein Bestätigungslink gilt hier nicht |

Anders als beim Löschen eines Kontos (#953) gilt ein Token, das vor dem Zurücksetzen ausgestellt wurde, bis zu seinem Ablauf weiter, höchstens eine Stunde ([Gültigkeit](#gültigkeit)). Beide Routen gehen am Web-Host und am Gateway ohne Sitzung und ohne Token durch, der Web-Host begrenzt sie je Client-Adresse.

## Teamkonto anlegen

Der Betreiber legt Teamkonten mit einem Befehl der Api an, so wie er auch die Migrationen startet. Es wird nichts von Hand in die Datenbank geschrieben.

```bash
dotnet Edvaniq.Services.Identity.Api.dll account set <name> < passwort.txt
```

Das Passwort kommt nur über die Standardeingabe, nie als Argument, sonst stünde es in der Prozessliste und der Shell-History. Ein Zeilenumbruch am Ende gehört nicht dazu. Gibt es das Konto schon, bekommt es das neue Passwort und behält seine ID, der Befehl lässt sich also beliebig oft ausführen. Er schreibt eine Zeile wie `created ben 3f2b9c1e-8d4a-4e0f-9b6a-2c7d1e5f4a10` oder `updated ben …` und endet mit 0. Ist der Name oder das Passwort ungültig, endet er mit 2 und nennt die Regel, bei einem anderen Fehler mit 1. Der Name besteht aus Kleinbuchstaben, Ziffern, Punkt, Bindestrich und Unterstrich, höchstens 64 Zeichen.

### Teamkonto für Tests

```bash
dotnet Edvaniq.Services.Identity.Api.dll account set <name> --test-double < passwort.txt
```

Mit `--test-double` ist das Konto für automatische Tests markiert, die Ausgabe endet dann mit `--test-double`. Seine Tokens tragen `test_double: true`. Content merkt sich das an jedem Dokument, das mit so einem Token eingefügt oder hochgeladen wird, und der Worker analysiert es mit der simulierten KI statt mit dem eingestellten Anbieter. So läuft ein Test gegen das ausgelieferte System ohne Kosten und mit festen Antworten. Setzen kann die Markierung nur dieser Befehl, keine Anfrage und kein Feld im Body. Ein `account set` ohne die Option nimmt sie wieder weg, schon eingefügte Dokumente behalten ihre.

## Konto-ID nachschlagen

```bash
dotnet Edvaniq.Services.Identity.Api.dll account id <name oder email>
```

Alle Services kennen einen Nutzer nur unter der ID seines Kontos, dem `sub` seiner Tokens. Der Befehl schreibt genau diese ID und endet mit 0, etwa für den [Export der Daten eines Nutzers](service-internals.md#daten-eines-nutzers-exportieren). Gibt es das Konto nicht, schreibt er `no account` auf die Fehlerausgabe und endet mit 3, bei einem anderen Fehler mit 1.

## Konto löschen

```bash
dotnet Edvaniq.Services.Identity.Api.dll account delete <name oder email>
```

Der Befehl entfernt ein Teamkonto über seinen Namen oder ein Nutzerkonto über seine Adresse (mit `@`, wie bei der Anmeldung), samt seinen Mails und Links, auf Anfrage eines Nutzers also auch dessen Konto. Er schickt im selben Speichern `UserDeleted` mit der ID des Kontos, also dem `sub` seiner Tokens. Daraufhin entfernt jeder Service alle Daten des Nutzers ([Nutzer löschen](service-internals.md#nutzer-löschen)). Gesendet wird über die Outbox: Der Befehl selbst braucht keinen Broker, die laufende Identity-Api schickt das Ereignis. Er schreibt nur `deleted <name>` und endet mit 0. In der [Liste der Löschungen](#stand-der-löschungen) steht danach, dass der Betreiber gelöscht hat, ohne Namen und Adresse. Gibt es den Namen nicht, schreibt er `no account <name>`, schickt nichts und endet ebenfalls mit 0, ein zweiter Lauf ist also harmlos. Bei einem anderen Fehler endet er mit 1.

### Stand der Löschungen

```bash
dotnet Edvaniq.Services.Identity.Api.dll deletions list
```

Der Befehl zeigt jede Kontolöschung mit einer eigenen Kennung, ob sie offen oder fertig ist, wann das Konto gelöscht wurde und wie oft Identity `UserDeleted` wiederholt hat. Am Ende der Zeile steht, wer die Löschung ausgelöst hat: `by user` der Nutzer selbst, `by operator` der Betreiber, `by retention` eine abgelaufene Frist. Bei älteren Löschungen fehlt die Angabe. Darunter steht je Service `open` oder `confirmed` mit Zeitpunkt in UTC. Offene Löschungen kommen zuerst, fertige bleiben 30 Tage in der Liste. Wessen Konto es war, zeigt der Befehl nicht. Gibt es keine Löschung, schreibt er `no deletions`. Er ändert nichts und endet mit 0, bei einem Fehler mit 1.

Bleibt ein Service länger als einen Tag offen, liegt es meist an seinem Consumer ([Wenn ein Ereignis dauerhaft scheitert](service-internals.md#wenn-ein-ereignis-dauerhaft-scheitert)). Läuft er wieder, bestätigt er von selbst, eine neue Löschung ist nicht nötig. Konten, die vor dieser Funktion gelöscht wurden, stehen nicht in der Liste.

## Exporte signieren

```bash
dotnet Edvaniq.Services.Identity.Api.dll origin sign < herkunft.json > herkunft.jws
dotnet Edvaniq.Services.Identity.Api.dll origin key
```

Jeder [Export der Daten eines Nutzers](service-internals.md#daten-eines-nutzers-exportieren) enthält `herkunft.json` mit dem SHA-256 jeder Datei. `origin sign` signiert diese Datei. Wird danach etwas am Export geändert, passt er nicht mehr zur Signatur.

Heraus kommt eine JWS in Kurzform (RFC 7515) mit ES256. Der Inhalt ist `herkunft.json`, unverändert Byte für Byte. Im Kopf stehen der Typ `edvaniq-export+jws`, die Kennung des Schlüssels in `kid` und der Zeitpunkt der Signatur in `iat`. Die Zeit kommt von der Uhr von Identity, nicht von einem Zeitstempeldienst.

Signiert wird nur, was genau so aussieht, wie ein Export es schreibt. Bei allem anderen endet der Befehl mit 2 und schreibt keine Signatur. Er vergleicht nicht mit der Datenbank, wer ihn ausführt, muss also den richtigen Export hineingeben.

Der Schlüssel steht in `Exports__SigningKey`, ein P-256-Schlüssel als PKCS#8 in Base64. Nimm nie den Signierschlüssel der Tokens. Fehlt er, startet Identity trotzdem, nur `origin` endet mit 1. `origin key` zeigt den öffentlichen Teil, mit dem jeder die Signatur prüfen kann.

Die Signatur gehört als `herkunft.jws` neben `herkunft.json` ins ZIP. `ExportCheck` in `Edvaniq.Provenance` prüft dann das ganze ZIP:

- `herkunft.json` ist genau der signierte Inhalt.
- Die Signatur stammt von einem Schlüssel, den der Aufrufer vorgibt. Ein Schlüssel oder ein anderes Verfahren im Kopf der Signatur zählt nicht.
- Im ZIP liegen genau die Dateien aus der Liste, jede mit ihrem SHA-256. Eine geänderte, entfernte oder zusätzliche Datei fällt auf und wird genannt.

## Einladungscodes

Registrieren kann sich nur, wer einen Einladungscode hat (#249). Die Codes verwaltet der Betreiber mit einem Befehl der Api, es gibt dafür keinen Weg über HTTP:

```bash
dotnet Edvaniq.Services.Identity.Api.dll invite create [anzahl]
dotnet Edvaniq.Services.Identity.Api.dll invite list
dotnet Edvaniq.Services.Identity.Api.dll invite revoke <kennung>
```

`invite create` legt einen Code an oder bis zu 100 auf einmal und schreibt je Code eine Zeile mit Kennung und Code, etwa `4QH7RA K7QX-4M2P-9ZTB`. Nur hier ist der Code zu sehen: Identity speichert allein seinen SHA-256-Hash, verlorene Codes lassen sich also nicht wieder anzeigen, nur widerrufen und neu anlegen. Ein Code hat 12 Zeichen aus Ziffern und Großbuchstaben ohne I, L, O und U. Beim Eintippen zählen Groß- und Kleinschreibung, Bindestriche und Leerzeichen nicht, ein O gilt als 0, ein I oder L als 1.

`invite list` zeigt je Code Kennung, Status (`open`, `redeemed` oder `revoked`) und den Zeitpunkt der letzten Änderung in UTC, nie den Code. Wer einen Code eingelöst hat, speichert Identity nicht. `invite revoke` widerruft einen offenen Code über seine Kennung, danach ist er nicht mehr einlösbar. Ein eingelöster oder schon widerrufener Code bleibt, wie er ist (`already redeemed <kennung>` bzw. `already revoked <kennung>`), eine unbekannte Kennung ergibt `no invite <kennung>`, alle drei enden mit 3. Ein Code wird höchstens einmal eingelöst, auch wenn zwei Registrierungen ihn gleichzeitig nutzen. Bei falschen Argumenten endet der Befehl mit 2, bei einem anderen Fehler mit 1.

## System-Mails

Identity schickt Mails wie die Bestätigung einer Adresse (#250) nicht direkt an den Mail-Dienst. Es merkt sich zuerst in seiner Datenbank, dass eine Mail dieser Art für das Konto fällig ist, im selben Speichern wie das Konto, um das es geht. Text und Link entstehen erst beim Versand durch einen Hintergrunddienst, und erst dann bekommt der Link sein Token, von dem Identity nur den SHA-256-Hash speichert. In der Datenbank liegt also nichts, mit dem man das Konto öffnen könnte. Der Hash steht dort schon vor dem Versand: Kommt eine Mail an, obwohl der Mail-Dienst einen Fehler oder gar nichts gemeldet hat, geht ihr Link trotzdem. In diesem Fall kann eine zweite Mail folgen. Ist eine Mail sicher verschickt, macht ihr Link ältere derselben Art ungültig. Eine Bestätigungsmail fällt weg, wenn die Adresse inzwischen bestätigt oder die Änderung der Adresse zurückgenommen ist. Ist der Mail-Dienst weg, geht keine verloren: Die Mail wartet und wird nach 1, 5 und 15 Minuten und danach stündlich noch einmal versucht. Nach 24 Stunden verfällt sie, gesendet oder nicht, denn ihr Link läuft spätestens dann ab. Wird ein Konto gelöscht, gehen seine Mails mit. Wartet eine Mail länger als 5 Minuten, erfährt der Nutzer, dass seine sich verspäten kann.

Die Mails sind kurzer deutscher Text ohne HTML, Bilder oder Zählpixel und ohne das Pseudonym, denn das hat der Nutzer selbst geschrieben. Sie verlinken nur auf die Web-App unter `Mail:PublicBaseUrl`, das muss eine HTTPS-Adresse sein, nur `localhost` darf für lokale Läufe HTTP nehmen. Ohne gültige Adresse startet Identity nicht. Ein Token steht im Fragment des Links (`/konto/bestaetigen#t=…`), der Browser schickt es also keinem Server, und es landet in keinem Zugriffslog.

`Mail:Provider` wählt den Versand: `Smtp` übergibt sie einem Mail-Dienst, `None` hält alle Mails zurück, solange keiner eingerichtet ist, dabei entsteht kein Token, `Recording` verschickt nichts und hält die Mails im Speicher, für Tests und lokale Läufe im AppHost. Im Log stehen von einer Mail nur Id, Art, Versuche und bei einem Fehler dessen Art und SMTP-Status, nie Adresse, Betreff oder Text.

Für `Smtp` reichen `Mail:Smtp:Host`, `Mail:Smtp:UserName` und `Mail:Smtp:Password`. Der Port ist ohne Angabe 587, der Absender ohne `Mail:Smtp:FromAddress` der Benutzername. Identity meldet sich nur über eine mit STARTTLS verschlüsselte Verbindung an. Bietet der Server das nicht, geht weder Passwort noch Mail hinaus, und die Mail wartet wie bei einem Ausfall. Port 465, der TLS vom ersten Byte an verlangt, geht nicht. Fehlt eine Angabe, startet Identity nicht und nennt die Einstellung, nie ihren Wert.

Manche Mails kann jeder auslösen, der eine Adresse kennt: einen neuen Bestätigungslink, einen Link zum Zurücksetzen des Passworts und den Hinweis, dass es schon ein Konto gibt. Damit niemand über Edvaniq ein Postfach flutet, gehen davon je Konto nur wenige hinaus, alle Arten zusammen gezählt. Darüber geht keine Mail hinaus, aber die Antwort bleibt dieselbe, sie verrät also kein Konto. Auch an der Dauer soll sich kein Konto zeigen: Identity stellt für jede Adresse dieselben Abfragen, nur eine Mail, die wirklich hinausgeht, kommt dazu. Eine verschickte Mail bleibt dafür ohne Text bis zum Ende ihrer 24 Stunden stehen. Dazu kommt am Web-Host eine Grenze je Client-Adresse, über der er mit 429, einem Satz für den Nutzer in `detail` und `Retry-After` antwortet.

## Registrierung

Ein Konto legt man mit E-Mail-Adresse, Passwort, Einladungscode, einem Spitznamen (Pseudonym) und dem Geburtsjahr an, mehr fragt Edvaniq nicht ab. Der Web-Host reicht `POST /api/identity/accounts` ohne Sitzung und ohne Token an Identity weiter (`POST /accounts`) und begrenzt die Registrierungen je Client-Adresse (`Login:RegistrationsPerClientPerHour`).

Auch Anmeldung, Bestätigung der Adresse und Zurücksetzen des Passworts begrenzt der Web-Host je Client-Adresse, jede für sich. Eine Schule teilt sich oft eine Adresse, deshalb kommt eine Klasse mit 30 Leuten auf jedem dieser Wege gleichzeitig durch, ein Test prüft das mit den ausgelieferten Werten. Sie stehen im Abschnitt `Login` der `appsettings.json` des Web-Hosts und lassen sich ohne Neubau über die Umgebung ändern, etwa mit `Login__PerClientPerMinute`.

Identity prüft zuerst alles, was der Nutzer eingegeben hat, und löst erst danach den Code ein, ein Tippfehler kostet also keinen Code. Das Pseudonym hat 3 bis 24 Zeichen aus Buchstaben, Ziffern, Leerzeichen, Punkt, Binde- und Unterstrich und mindestens einen Buchstaben, ein `@` geht nicht. Es muss nicht eindeutig sein und kommt in kein Token. Das Geburtsjahr muss 10 bis 100 Jahre zurückliegen ([Freigabe Minderjähriger](#freigabe-minderjähriger)). Code und neues Konto werden in einer Transaktion gespeichert, von zwei Registrierungen mit demselben Code zur selben Zeit bekommt nur eine das Konto.

Die Antwort ist `202` mit `{"mailDelayed": false}`, gleich, ob es die Adresse schon gibt oder nicht. Das Passwort wird in jedem Fall gehasht, bevor Identity nach der Adresse sucht, der teuerste Schritt kostet also für jede Adresse gleich viel. Gibt es ein bestätigtes Konto mit der Adresse, verbraucht die Registrierung den Code trotzdem und schickt an die Adresse eine Mail, dass sie schon ein Konto hat, im Rahmen der Grenze je Konto ([System-Mails](#system-mails)). So verrät weder die Antwort noch ein zweiter Versuch mit demselben Code, wer registriert ist. Ein noch unbestätigtes Konto mit der Adresse ersetzt die neue Registrierung, sonst könnte jemand eine fremde Adresse belegen. `mailDelayed` ist `true`, wenn Mails gerade länger warten als sonst (siehe System-Mails). Ein neues Konto ist unbestätigt und kann sich erst nach der Bestätigung seiner Adresse anmelden.

Eine Ablehnung ist ein Problem mit Status 400, dem Satz für den Nutzer als `title` und einem `code`: `consent_missing`, `consent_outdated`, `invite_missing`, `invite_invalid`, `invite_redeemed`, `invite_revoked`, `email_invalid`, `password_rules`, `pseudonym_invalid` oder `birth_year_invalid`. Zu viele Registrierungen von einer Client-Adresse beantwortet der Web-Host mit 429 und `Retry-After`. Die Grenze ist hoch genug für eine Schulklasse hinter einem gemeinsamen Anschluss, der eigentliche Schutz ist der Einladungscode.

Zur Registrierung gehört die Zustimmung zu Nutzungsbedingungen und Datenschutzerklärung in ihrer aktuellen Fassung (#261): `acceptedTermsVersion` und `acceptedPrivacyVersion` müssen genau die Versionen nennen, die `GET /api/identity/legal-versions` liefert (`{"termsVersion": "…", "privacyVersion": "…"}`, öffentlich, darf ein paar Minuten im Cache liegen). Fehlt eine, antwortet Identity mit `consent_missing`, ist eine veraltet, mit `consent_outdated`, beides bevor der Einladungscode eingelöst wird. Am Konto stehen danach beide Versionen und der Zeitpunkt. Den Nachweis liest der Betreiber mit `account consent <email>`, nur auf der Konsole. Bis die Rechtstexte selbst versioniert in der App stehen (#260), kommen die Versionen aus der Konfiguration (`Legal:TermsVersion`, `Legal:PrivacyVersion`).

## Bestätigung der Adresse

Nach der Registrierung bekommt die Adresse eine Mail mit einem Link, der ab dem Versand 24 Stunden gilt und nur einmal, auch wenn er zweimal gleichzeitig benutzt wird. Die Seite hinter dem Link schickt das Token aus dem Fragment an `POST /api/identity/accounts/confirmations` mit `{"token": "…"}`. Die Antwort ist `204`, danach kann sich das Konto anmelden. Ein abgelaufener, schon benutzter oder unbekannter Link ergibt 400 mit dem `code` `token_expired`, `token_used` oder `token_invalid`. Identity speichert vom Token nur den SHA-256-Hash.

Wer laut Geburtsjahr minderjährig sein könnte, also das Geburtsjahr liegt weniger als 19 Jahre zurück, ist nach der Bestätigung noch nicht aktiv: Das Konto wartet auf die Freigabe durch den Betreiber, eine Anmeldung ergibt bis dahin `awaiting_approval`.

Einen neuen Link fordert man mit `POST /api/identity/accounts/confirmations/resend` und `{"email": "…"}` an. Die Antwort ist immer `202` mit `{"mailDelayed": …, "notice": "…"}` wie beim [Zurücksetzen des Passworts](#passwort-zurücksetzen), ob es die Adresse gibt, ob sie schon bestätigt ist oder ob zu oft gefragt wurde, bleibt offen. Ein neuer Link macht ältere ungültig. Es gelten die Grenzen aus [System-Mails](#system-mails), und solange die vorige Mail noch nicht verschickt ist, kommt keine neue dazu. Viele Anfragen gleichzeitig zählen wie nacheinander.

Ein Konto, dessen Adresse nicht binnen 7 Tagen bestätigt ist, löscht Identity samt seinen Mails und Links. Es hat sich nie angemeldet, andere Services haben also nichts davon. Sein Einladungscode bleibt verbraucht, denn Identity speichert nicht, wer welchen Code eingelöst hat. Für einen neuen Versuch braucht es einen neuen Code. Abgelaufene Links, auch die zum Zurücksetzen des Passworts, verschwinden eine Woche nach ihrem Ablauf, bis dahin antworten sie mit `token_expired`.

Ohne Mail-Dienst oder wenn eine Mail nicht ankommt, bestätigt der Betreiber eine Adresse von Hand, mit derselben Altersregel:

```bash
dotnet Edvaniq.Services.Identity.Api.dll account confirm <email>
```

Der Befehl schreibt `confirmed` oder, wenn es kein unbestätigtes Konto mit der Adresse gibt, `no account`, sonst nichts.

## Kontodaten berichtigen

Stimmt eine Angabe eines Nutzerkontos nicht, berichtigt sie der Betreiber, jede für sich:

```bash
dotnet Edvaniq.Services.Identity.Api.dll account correct email
dotnet Edvaniq.Services.Identity.Api.dll account correct pseudonym
dotnet Edvaniq.Services.Identity.Api.dll account correct birthyear
```

Der Befehl liest zwei Zeilen von der Standardeingabe: die jetzige Adresse des Kontos und den neuen Wert. Beides steht damit weder in der Prozessliste noch in der Shell-History, und im Log nur die Konto-ID und das Feld. Es gelten die Regeln der [Registrierung](#registrierung). Die ID des Kontos bleibt, deshalb behält der Nutzer seine Lernziele, sein Material und seinen Lernstand.

| Ausgabe | Exit-Code | Bedeutung |
|---|---|---|
| `corrected` | 0 | Der neue Wert gilt. |
| `corrected, waits for approval` | 0 | Das neue Geburtsjahr gilt, das Konto wartet auf die [Freigabe](#freigabe-minderjähriger). |
| `waits for confirmation` | 0 | Der Link an die neue Adresse ist beauftragt, bis zum Klick gilt die alte. |
| `kept, no new address waits` | 0 | Der neue Wert ist die jetzige Adresse. Eine Änderung, die noch auf ihren Klick wartet, ist damit zurückgenommen. |
| `address in use` | 3 | Ein anderes Konto hat die Adresse. Nichts ist geändert, niemand bekommt eine Mail. |
| `no account` | 3 | Es gibt kein Nutzerkonto mit der jetzigen Adresse. |
| ein Satz mit der Regel | 2 | Der Wert ist ungültig, nichts ist geändert. |

Eine neue Adresse gilt erst, wenn jemand den Link öffnet, den Identity an sie schickt. Er führt auf dieselbe Seite wie der bei der [Bestätigung der Adresse](#bestätigung-der-adresse), gilt ebenfalls 24 Stunden und nur einmal. Die alte Adresse bekommt vorher einen Hinweis, dass sich etwas ändern soll, ohne die neue zu nennen. Erst wenn er verschickt ist, geht der Link hinaus. Lehnt der Mail-Dienst die alte Adresse endgültig ab, geht er ohne Hinweis hinaus. Mit dem Klick werden Links ungültig, die noch an die alte Adresse gingen. Hat bis dahin ein anderes bestätigtes Konto die neue Adresse, ergibt der Link `token_invalid`, und alles bleibt, wie es war. Ein weiterer Befehl ersetzt den vorigen samt seinem Link. Klickt niemand, löscht Identity die neue Adresse nach Ablauf des Links, bei einem [gesperrten](#konto-sperren) Konto erst nach dem Öffnen. Ein noch unbestätigtes Konto bestätigt der Klick gleich mit.

Beim Geburtsjahr gilt dieselbe Altersregel wie bei der Bestätigung: Macht das neue Jahr ein aktives Konto minderjährig, wartet es auf die Freigabe, es sei denn, sie liegt schon vor. Der Nutzer bekommt darüber eine Mail ([Ungenutzte Konten](#ungenutzte-konten)). Ein wartendes Konto, das nach dem neuen Jahr volljährig ist, wird aktiv. Ein Token, das vorher ausgestellt wurde, gilt bis zu seinem Ablauf weiter, höchstens eine Stunde.

## Konto sperren

Der Betreiber kann jedes Konto sperren und wieder öffnen, Teamkonten eingeschlossen:

```bash
dotnet Edvaniq.Services.Identity.Api.dll account suspend
dotnet Edvaniq.Services.Identity.Api.dll account unsuspend [--new-password]
```

Der Befehl liest den Namen oder die Adresse von der Standardeingabe und schreibt `suspended` oder `unsuspended`. War das Konto schon gesperrt oder gar nicht gesperrt, schreibt er `already suspended` oder `not suspended` und ändert nichts. Alle vier enden mit 0, `no account` mit 3. Wartet beim Sperren eine [neue Adresse](#kontodaten-berichtigen) auf ihre Bestätigung, nimmt er sie zurück, denn sie könnte von einem Fremden kommen. Er schreibt dann `suspended, the waiting new address is withdrawn`. Im Log steht nur die Konto-ID.

Solange ein Konto gesperrt ist:

- Die Anmeldung antwortet wie bei einem falschen Passwort, auch mit dem richtigen. Ob es das Konto gibt, verrät sie nicht.
- Passwort zurücksetzen und erneutes Bestätigen antworten wie immer, schicken aber keine Mail. Links aus früheren Mails ergeben `token_invalid`, sind damit aber nicht verbraucht. Mails mit einem solchen Link, die noch warten, fallen weg.
- Eine neue Adresse kann der Betreiber während der Sperre eintragen. Hinweis und Link gehen hinaus, und der Klick setzt die Adresse, das Konto bleibt aber gesperrt.
- Ein Token, das vorher ausgestellt wurde, gilt bei den anderen Services bis zu seinem Ablauf weiter, höchstens eine Stunde. Identity selbst lehnt es sofort mit 401 ab. Passwort ändern und Konto löschen gehen damit nicht mehr.
- Alle Daten bleiben liegen. Löschen kann das Konto nur noch der Betreiber.

Die Sperre steht neben dem Zustand des Kontos und ändert ihn nicht. Nach dem Öffnen ist alles wie vorher, bis auf zwei Dinge: Eine zurückgenommene neue Adresse bleibt weg, und die Frist für [ungenutzte Konten](#ungenutzte-konten) beginnt neu. Ein Konto, das auf seine Bestätigung oder die [Freigabe](#freigabe-minderjähriger) wartete, wartet wieder. Ein unbestätigtes Konto behält während der Sperre seine Adresse und wird nicht aufgeräumt, danach gilt die Frist wieder ab der Registrierung.

Hat jemand das Konto übernommen, kennt er das alte Passwort. Mit `--new-password` gilt es nach dem Öffnen nicht mehr, ebenso wenig wie offene Links zum Zurücksetzen. Hinein führt dann nur „Passwort vergessen“ über die Adresse des Kontos. Solange eine neue Adresse auf ihre Bestätigung wartet, bleibt das Konto mit dieser Option gesperrt, weil der Link sonst noch an die alte ginge: `still suspended, a new address waits`, Exit-Code 3. Für ein Teamkonto setzt der Betreiber stattdessen mit `account set` ein neues Passwort, auch während der Sperre.

## Freigabe Minderjähriger

Registrieren kann sich, wer in diesem Jahr mindestens 10 wird. Wer jünger ist, bekommt `birth_year_invalid` mit einem Satz, der das Mindestalter nennt. Das gilt nur bei der Registrierung, bestehende Konten bleiben.

Wer laut Geburtsjahr minderjährig sein könnte, braucht die schriftliche Einwilligung der Eltern. Die Regel nimmt nur das Geburtsjahr und entscheidet im Zweifel für minderjährig: Volljährig ist ein Konto erst, wenn das Geburtsjahr mindestens 19 Jahre zurückliegt. Ein volljähriges Konto ist nach der Bestätigung sofort aktiv, ein minderjähriges wartet. Bei der Anmeldung bekommt es `awaiting_approval` mit einem Hinweis, wie es weitergeht.

Ist die Einwilligung da, gibt der Betreiber das Konto frei. Edvaniq speichert davon nur das Datum der Freigabe, nicht die Einwilligung selbst:

```bash
dotnet Edvaniq.Services.Identity.Api.dll account pending
dotnet Edvaniq.Services.Identity.Api.dll account approve <email>
dotnet Edvaniq.Services.Identity.Api.dll account revoke <email>
```

`account pending` listet die wartenden Konten mit Adresse, Geburtsjahr und Datum der Bestätigung, die Adresse nur auf der Konsole, nie im Log. `account approve` gibt ein wartendes Konto frei und schreibt `approved`. `account revoke` nimmt eine Freigabe zurück, das Konto wartet dann wieder, und schreibt `revoked`. Gibt es kein passendes Konto, schreiben beide `no account`. Ein Token, das vor dem Widerruf ausgestellt wurde, gilt bis zu seinem Ablauf weiter, höchstens eine Stunde.

## Ungenutzte Konten

Identity löscht Konten, die niemand mehr braucht, auf demselben Weg wie bei der [Löschung durch den Nutzer](#eigenes-konto-löschen): mit `UserDeleted` an alle Services und einem Eintrag im [Stand der Löschungen](#stand-der-löschungen). Teamkonten sind ausgenommen.

- **Warten auf die Freigabe:** Fehlt sie 30 Tage lang, geht das Konto ohne weitere Mail.
- **Freigabe fehlt nachträglich:** Das gilt nach `account revoke` und wenn ein [berichtigtes Geburtsjahr](#kontodaten-berichtigen) ein aktives Konto minderjährig macht. Der Nutzer bekommt eine Mail mit dem Tag, an dem sein Konto gelöscht wird, frühestens 30 Tage danach und 30 Tage nach dem Versand. Gibt der Betreiber das Konto vorher wieder frei, bleibt es, und eine noch wartende Mail fällt weg.
- **Keine Anmeldung:** Nach 11 Monaten bekommt der Nutzer eine Mail mit dem Tag, ab dem sein Konto gelöscht wird. Gelöscht wird nach 12 Monaten, aber frühestens 30 Tage nach dem Versand dieser Mail. Eine Anmeldung bis dahin behält das Konto, und die Frist beginnt neu.

Ein [gesperrtes Konto](#konto-sperren) löscht Identity nicht von selbst und kündigt auch nichts an. Öffnet der Betreiber es wieder, beginnt die Frist neu. Nach einem Wechsel der Adresse zählt eine Ankündigung an die alte nicht mehr.

Geht die Mail nicht hinaus, bleibt das Konto. Identity versucht es weiter und schreibt eine Warnung ins Log, wenn eine Ankündigung einen Tag lang nicht zustellbar war. Eine Ausnahme sind Adressen, die der Mail-Dienst selbst ablehnt ([warum](decisions/deletion.md#konten-ohne-erreichbare-adresse)).

Von der letzten Anmeldung speichert Identity nur den Tag. Für Konten, die es schon vor dieser Regel gab, ist er nicht bekannt, ihre Frist beginnt mit dem ersten Lauf danach. Ein Lauf löscht höchstens 50 Konten, eine falsch gestellte Uhr richtet so nur begrenzten Schaden an.
