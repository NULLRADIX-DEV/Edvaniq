# Deploy

Ein Deploy bringt alle Prozesse eines Commits auf `main` gemeinsam auf den Server. Er startet nur von Hand, und genau das ist die Freigabe. Was niemand bewusst ausrollt, geht nicht live. Für Deploy und Rollback reicht GitHub, Zugang zum Server brauchst du dafür nicht.

## Voraussetzungen

Du brauchst in der Org `NULLRADIX-DEV` mindestens die Rolle „Write“ im Repo, sonst fehlt in Actions der Knopf „Run workflow“. Ausrollen lässt sich nur ein Commit, der auf `main` liegt. Das prüft der Workflow selbst, und das Environment `production` gibt seine Schlüssel nur an Läufe von `main` heraus.

Wer Server-Zugang hat, findet Benutzer, Verzeichnis und Port von Edvaniq im privaten Betriebshandbuch.

## Einen Commit ausrollen

1. Den Pull Request auf `main` mergen.
2. Auf die CI warten. Nach dem Merge läuft „CI“ auf `main` noch einmal, je nach Andrang 15 bis 50 Minuten, und erst ihr letzter Schritt lädt die Images hoch. Der Lauf für den Merge-Commit muss grün sein, in seiner Zusammenfassung steht dann „Pushed 10 of 10 images“.
3. Actions → „Deploy“ → „Run workflow“. „environment“ bleibt `production`. „commit“ bleibt leer für den aktuellen Stand von `main`, für einen älteren Commit von `main` trägst du 7 bis 40 Zeichen seines Hashs ein. „rollback“ bleibt aus.

Ein Lauf dauert meist 3 bis 4 Minuten. Es läuft immer nur ein Deploy, ein zweiter wartet auf den ersten.

Bringt der Commit einen neuen Service mit eigener Datenbank mit, muss diese Datenbank auf dem Server schon angelegt sein. Das erledigt vorher jemand mit Server-Zugang, sonst bricht der Deploy vor dem Umschalten ab.

## Was dabei passiert

Der Workflow schickt nur `deploy/compose.yml` aus genau diesem Commit an den Server. Dort läuft Edvaniq getrennt von anderen Apps und mit festen Grenzen für Speicher und CPU. So kann Edvaniq keine andere App stören, und umgekehrt.

Der Server prüft die Compose-Datei und holt die Images des Commits. Danach sichert er die Datenbank, führt die Migrationen aus und schaltet erst dann alle Dienste um. Er wartet, bis jeder Container healthy ist. Scheitert etwas vor dem Umschalten, läuft der alte Stand unverändert weiter. Scheitert das Umschalten selbst, startet der Server den vorherigen Stand wieder, alte und neue Prozesse laufen also nie gemischt. Nur in zwei Fällen gibt es keinen vorherigen Stand. Scheitert der allererste Deploy, fährt der Server alles herunter. Scheitert ein erneuter Deploy des Commits, der gerade läuft, muss jemand auf dem Server nachsehen.

## Hat es geklappt?

Ist der Lauf grün, steht in seiner Zusammenfassung „Deployed `<commit>`“ und darunter der Stand davor, zu dem ein Rollback zurückginge.

Nach dem Umschalten prüft `deploy/smoke-test.sh` die App von außen, über die öffentliche Adresse: Die Shell lädt, und ein Ping geht über Web-Host, Gateway und Planning in dessen Datenbank und zurück. Der neue Stand bekommt dafür bis zu sechs Versuche im Abstand von 10 Sekunden. Der ganze Smoke-Test samt Durchstich darf höchstens vier Minuten dauern. Hängt die App länger, bricht er mit „Smoke test stopped after 240 s“ und dem letzten Schritt ab, damit für den Rollback genug Zeit bleibt. Scheitert der Test, rollt der Workflow selbst auf den vorherigen Stand zurück, prüft auch den und meldet den Lauf als fehlgeschlagen. Die Zusammenfassung nennt dann „Smoke test of `<commit>` failed“ und „Rolled back automatically to `<commit>`“. Nach einem Rollback per Häkchen rollt er bei einem roten Test nicht noch einmal zurück. Das Skript kommt aus dem ausgerollten Commit, ein neuer Stand bringt also seine eigene Prüfung mit.

Danach geht der Smoke-Test einmal den ganzen Durchstich: Er meldet sich an, legt ein Lernziel an, fügt einen Text ein, wartet auf die Analyse und die Themen, holt den Plan für heute, stellt eine Frage, beantwortet sie richtig und wartet, bis die Mastery die Antwort kennt und der Plan das Thema nach hinten schiebt. Dann startet er eine Session auf einem offenen Block, beantwortet ihre Verständnisfragen, schließt sie ab und prüft das Ergebnis: alle Antworten richtig, die Mastery gestiegen, der Block erledigt. Zum Schluss kommen die Karten dran: Er beantwortet eine Frage falsch, speichert sie als Karte und wartet, bis der Plan eine fällige Karte mehr nennt. Dann bewertet er in einer Bonus-Wiederholung bis zu drei Karten, darunter die neue, und prüft, dass sie heute nicht mehr fällig sind und die Mastery die Bewertung kennt. Den Wiederholungsblock im Plan gibt es für ein neues Konto erst am zweiten Lerntag, ihn prüft die CI (`SecondDayFlowTests`). Direkt nach dem Umschalten kann im Plan die Zahl der Karten noch fehlen oder ein Service noch nicht erreichbar sein (502 oder 503). Beim Anlegen des Lernziels und bei den Karten fragt der Test dann weiter, höchstens bis zu seiner Grenze von 180 Sekunden für den ganzen Durchstich. Bei jedem Schritt steht im Log, wie viele Sekunden seit dem Start vergangen sind. Wechselt unterwegs um 04:00 Uhr der Lerntag, wiederholt er den betroffenen Teil genau einmal. Dafür legt der Workflow vor jedem Smoke-Test ein Wegwerf-Teamkonto mit `--test-double` an ([Teamkonto für Tests](tokens.md#teamkonto-für-tests)), dessen Material die simulierte KI analysiert, und löscht es danach mit `account delete`, auch wenn der Test scheitert oder der Lauf abgebrochen wird. Mit dem Konto verschwinden über `UserDeleted` alle Testdaten in allen Services. Die Konten legen die Dienste `smoke-prepare` und `smoke-cleanup` im Compose-Profil `smoke` an und löschen sie, `compose up` startet die beiden nie. Scheitert ein Schritt, nennt das Log ihn, etwa „Walkthrough failed at step 7/18 (question)“, und der Workflow rollt wie oben zurück. Dasselbe Skript läuft schon in der CI gegen Web-Host, Gateway und Services (`SmokeTestScriptTests`), ein Skript, das nicht zum Code passt, fällt also im Pull Request auf.

Derselbe Smoke-Test läuft einmal am Tag auch ohne Deploy, über den Workflow „Smoke test“, damit ein Ausfall nicht erst beim nächsten Deploy auffällt. Er nimmt das Skript aus dem Commit, der gerade läuft, und wartet, solange ein Deploy unterwegs ist. Schlägt er fehl, rollt er nichts zurück, sondern meldet dem Team den Schritt, an dem es hakt. Du kannst ihn unter Actions auch von Hand starten.

Ein Ausfall des echten KI-Anbieters rollt nichts zurück: Der vorherige Stand nutzt denselben Anbieter mit demselben Schlüssel, ein Rollback würde also nicht helfen. Der Durchstich läuft mit der simulierten KI und bleibt deshalb grün. Danach fragt das Skript den [Zustand des Anbieters](service-internals.md#zustand-des-ki-anbieters) ab und meldet einen Ausfall als Warnung im Log und in der Zusammenfassung des Laufs, etwa „KI-Anbieter nicht erreichbar seit 2026-12-24 18:30 UTC“. Eigene Warnungen gibt es, wenn der Anbieter unseren Zugang ablehnt oder der Zustand unbekannt ist. Scheitert der Durchstich selbst, rollt der Workflow wie sonst zurück, die Warnung steht dann nur als Hinweis dabei.

Echte Nutzer merken vom Smoke-Test nichts. Sein Konto zählt nur auf die eigenen Tageskontingente, kostet kein KI-Budget und braucht keinen Einladungscode. Ohne Bezug zum Konto bleibt übrig:

- die Aufrufe der simulierten KI als Tagessummen, im [Kostenbericht](architecture.md#kosten) getrennt von den echten
- die Pings in Planning, 30 Tage lang
- der Vermerk über die Löschung, 30 Tage lang nur mit einem Hash der Konto-ID ([Löschen](decisions/deletion.md))

Wer die Nutzung auswertet, zählt nur Konten der Art `User`. Teamkonten gehören dem Team und dem Smoke-Test, auch wenn gerade ein Lauf unterwegs ist.

Nach einem grünen Deploy baut ein eigener Workflow das signierte Android-Bundle ([Signiertes Bundle für den Play Store](decisions/android-app.md#signiertes-bundle-für-den-play-store)).

Ist der Deploy rot, nennt die letzte Zeile im Log den Grund. Endet sie mit „nothing changed“ oder „the services were not switched“, läuft der alte Stand weiter. Die Meldungen, die du selbst beheben kannst:

| Meldung | Was tun |
|---|---|
| `not all images of … are available` | Meist zu früh gestartet. Warten, bis „CI“ auf `main` für diesen Commit grün ist, dann neu starten. Ist sie schon grün und steht darüber `connection reset by peer`, hatte GitHub beim Laden der Images einen Aussetzer. Dann reicht ein neuer Start. |
| `… has revision …` | Ein Image gehört zu einem anderen Commit. Nie von Hand taggen, sondern „CI“ auf `main` für diesen Commit neu laufen lassen. |
| `'…' is not a commit hash`, `Unknown commit …`, `… is not on main` | Im Feld „commit“ steht kein Commit von `main`. Leer lassen oder den richtigen Hash eintragen. |
| `… has no deploy/compose.yml` | Der Commit ist älter als der Deploy, er lässt sich nicht ausrollen. |
| `Either a commit or rollback, not both` | Nur eines von beiden setzen. |
| `compose.yml breaks the platform rules` | Ein Dienst in `deploy/compose.yml` hält die Regeln nicht ein, meist fehlt die Härtung aus dem Anker ([Neuer Prozess](#neuer-prozess)) oder ein Port liegt außerhalb des Bereichs der App. Die Änderung zurücknehmen. |
| `compose.yml is invalid or an env file is missing` | Lokal mit `docker compose config` prüfen. Bei einem neuen Service fehlt meist seine Datenbank auf dem Server. |
| `<name>-migrate failed …` | Die Migration ist gescheitert, die Services laufen auf dem alten Stand. Fix per Pull Request, dann neu deployen. |
| `Rollback failed: no previous release …` | Es gibt noch keinen vorherigen Stand. Einen älteren Commit normal deployen. |
| `another deploy is running` | Warten und neu starten. |

Alle anderen Meldungen deuten auf den Server hin, dann hilft jemand mit Server-Zugang. Das Actions-Log ist öffentlich, deshalb nennt der Server dort keine Pfade, Hosts oder Benutzer.

## Welcher Stand läuft

Ein Deploy bringt immer einen ganzen Commit aus, nie einzelne Prozesse. Jedes eigene Image in `deploy/compose.yml` heißt `…:sha-${APP_COMMIT}`, der Server setzt `APP_COMMIT` auf den ausgerollten Commit, und jedes Image trägt diesen Commit zusätzlich im Label `org.opencontainers.image.revision`. Fremde Images wie MySQL und NATS stehen dort mit Tag und Digest (`mysql:9.7@sha256:…`). Derselbe Commit holt also auch Monate später genau dieselben Images, auf dem alten Server wie auf einem frischen. Dependabot zieht Tag und Digest gemeinsam nach. `ComposeImageTests` lässt kein Image ohne Commit oder Digest durch.

Jeder Prozess schreibt beim Start `Commit: <sha>` ins Log, auch die Worker. Ohne Commit, etwa bei einem lokalen Build außerhalb von Git, steht dort `unknown`. Nach außen gibt die App den Commit nicht preis.

Ein Prozess, der nach dem Start neu startet, bricht die Auslieferung ab, auch wenn er keinen Health-Check hat. Dann läuft wieder der vorherige Stand.

## Rollback

Den brauchst du, wenn der neue Stand zwar läuft, aber fachlich kaputt ist. Scheitert schon der Deploy, ist kein Rollback nötig, denn dann läuft der vorherige Stand ohnehin wieder.

1. Actions → „Deploy“ → „Run workflow“
2. „rollback“ anhaken und „commit“ leer lassen.

Nach 1 bis 2 Minuten ist der Lauf grün, und die Zusammenfassung nennt den Commit, der jetzt läuft. Der Rollback durchläuft dieselben Prüfungen wie ein Deploy, und scheitert er, läuft der aktuelle Stand weiter. Die Images des vorherigen Stands liegen noch auf dem Server, er braucht also die Registry nicht.

Danach ist der kaputte Stand der „vorherige“. Ein zweiter Rollback ginge also wieder nach vorn, und ein Deploy ohne Commit rollt `main` aus, also wieder den Fehler. Deploye deshalb erst, wenn der Fix auf `main` ist. Weiter zurück als einen Stand geht es mit einem normalen Deploy und dem alten Commit im Feld „commit“. Dessen Images holt der Server dann wieder aus der Registry.

Ein Rollback macht Migrationen nicht rückgängig. Dafür gibt es die Sicherung vor jedem Deploy, die jemand mit Server-Zugang einspielen kann.

Angemeldete Nutzer bleiben bei Deploy, Rollback und Neustart angemeldet. Das Sitzungs-Cookie verschlüsselt der Web-Host mit Schlüsseln, die nicht im Image liegen, sondern in einem Verzeichnis der Betriebsumgebung, das `deploy/compose.yml` nach `/keys` einbindet. Jeder neue Container liest dort dieselben Schlüssel und erkennt die Cookies seines Vorgängers. Gesichert werden sie mit den übrigen Daten der App. Der CI-Job „Container images“ prüft, dass nur `db` seine Daten und `web` seine Schlüssel einbindet.

## Hotfix

Ein Hotfix behebt einen kritischen Fehler, der live ist und nicht auf den nächsten Deploy warten kann. Kam der Fehler erst mit dem letzten Deploy, hilft den Nutzern zuerst ein [Rollback](#rollback), und der Fix kann in Ruhe folgen.

Auf `main` liegen meist schon Änderungen, die noch nicht live sind und mit einem Hotfix auch nicht live gehen sollen. Deshalb zweigt er vom laufenden Stand ab, und ausgerollt wird genau der Commit mit dem Fix.

1. Den laufenden Commit aus der Zusammenfassung des letzten grünen Deploys oder Rollbacks nehmen und davon abzweigen: `git switch -c fix/<thema> <commit>`.
2. Den Fehler beheben, mit einem Test, der ohne den Fix rot ist. Mehr kommt nicht in den Branch.
3. Pull Request gegen `main`, mit CI und Review wie immer. Gibt es Konflikte, holst du `main` als allerletzten Schritt in den Branch und merkst dir den Commit davor.
4. Mit „Create a merge commit“ mergen. Bei „Rebase and merge“ entstehen neue Commits, und der getestete Fix läge nicht auf `main`.
5. Actions -> „CI“ -> „Run workflow“, Branch `main`, bei „commit“ den vollen Hash des Fixes eintragen, also den letzten Commit des Branches oder bei Konflikten den gemerkten. Andere Zwischenstände lehnt der Lauf ab, weil sie niemand als Ganzes geprüft hat. Der Lauf testet genau diesen Commit und lädt danach seine Images hoch. Ein Merge auf `main` verdrängt ihn nicht.
6. Denselben Hash [ausrollen](#einen-commit-ausrollen).

Fertig ist der Hotfix, wenn der Smoke-Test grün ist und der Fehler live nicht mehr auftritt. Der nächste Deploy von `main` enthält den Fix von selbst.

Vom Pull Request bis zum grünen Smoke-Test vergehen 30 bis 40 Minuten, wenn sonst wenig läuft, bei vollen Runnern auch zwei Stunden. Halten andere Läufe die Runner besetzt, darf sie abbrechen, wer den Hotfix verantwortet. Sag den anderen vorher Bescheid, denn ein abgebrochener Lauf auf `main` hinterlässt keine Images.

Ein Hotfix enthält keine Migration. Auf `main` können ältere Migrationen warten, die der Server noch nicht kennt. Er würde sie dann in einer anderen Reihenfolge ausführen als jede Datenbank in den Tests. Außerdem beschreibt EF Core das ganze Modell in einer Datei, die beim Merge mit `main` leicht kollidiert. Geht es nicht ohne Migration, rollst du `main` als Ganzes aus.

Der Lauf aus Schritt 5 nimmt den Workflow von `main`, den Code aber vom Fix. Solange sich `.github/workflows/ci.yml` seit dem laufenden Stand nicht geändert hat, passt beides sicher zusammen, das zeigt `git diff <commit> origin/main -- .github/workflows/ci.yml`. Kritisch sind Änderungen, die gemeinsam mit `deploy/compose.yml` oder den Prüfskripten unter `deploy/` kamen, etwa ein neues Netz. Dann wird der Lauf rot und lädt nichts hoch. Auch hier bleibt nur, `main` als Ganzes auszurollen.

## Auf einen getaggten Stand zurück

Vor einer Demo oder einem anderen wichtigen Termin soll es einen Stand geben, zu dem man samt Daten sicher zurückkommt, auch wenn danach mehrere Deploys kamen. Dafür bekommt ein Commit von `main`, der auf dem Server lief und dessen Smoke-Test grün war, einen Tag `stand-<JJJJ-MM-TT>`, etwa `stand-2026-11-16`. Die Images hängen ohnehin am Commit, der Tag gibt ihm nur einen Namen.

Diese Tags entstehen nur über den Workflow „Tag stand“, nie von Hand:

1. Actions → „Tag stand“ → „Run workflow“, Branch `main`.
2. Bei „commit“ den vollen Hash eintragen, den der Deploy in seiner Zusammenfassung nennt, bei „date“ das Datum als `JJJJ-MM-TT`.

Der Workflow sucht den jüngsten Deploy, der genau diesen Commit nach `production` ausgerollt hat, und setzt den Tag nur, wenn dieser Lauf grün war und der Smoke-Test bis zum Ende durchlief. Ein späterer Rollback auf einen anderen Stand ändert daran nichts. Ist der Lauf rot, blieb ein Smoke-Konto liegen, läuft gerade ein Deploy oder ist ein nötiges Log nicht mehr lesbar, gibt es keinen Tag, und die letzte Zeile im Log nennt den Grund. Dann den Commit noch einmal ausrollen und danach taggen. Logs hebt GitHub nur begrenzt auf, tagge also bald nach dem Deploy. Einen vorhandenen Tag verschiebt der Workflow nie.

Zurück geht es in drei Schritten, zusammen in unter 30 Minuten:

1. Den Commit des Tags normal ausrollen. Das Feld „commit“ nimmt nur einen Hash, den liefert `git rev-parse stand-2026-11-16^{commit}`. Danach läuft der Code des Tags, die Datenbanken stehen aber noch auf dem neueren Stand. Das geht, weil Migrationen abwärtsverträglich sind und ein älteres Image die Datenbank nie herunterstuft.
2. Jemand mit Server-Zugang spielt alle Datenbanken aus der Sicherung zurück, die der erste Deploy nach dem Tag angelegt hat. Sie enthält alle Daten bis zu dem Moment, in dem der getaggte Stand verlassen wurde, im Schema des Tags. Alle Services kommen aus derselben Sicherung, damit ihre Ereignisse zueinander passen. Wie das geht, steht im Betriebshandbuch.
3. Denselben Commit noch einmal ausrollen. Sein Smoke-Test geht den Kernfluss von außen durch und zeigt, dass Code und Daten zusammenpassen.

Was nach dem Verlassen des Tags an Daten dazukam, ist danach weg, und mit den Datenbanken verschwinden auch die Migrationen, die später kamen. Bevor du wieder `main` ausrollst, muss der Fehler dort behoben sein, sonst wiederholt sich der Absprung.

## Migrationen

Das Schema ändert sich nur im Deploy, nie beim Start eines Service. Ein Migrationsschritt ist ein eigener Dienst in `deploy/compose.yml`, so wie lokal die Ressource `<name>-migrate` im AppHost. Er nutzt das Image der API mit dem Befehl `migrate` und gehört zum Profil `migrate`, deshalb startet ihn `compose up` nie. Dazu kommen `restart: "no"` und kein Health-Check. Die CI prüft, dass jedes `AddMigration` im AppHost so einen Dienst hat.

Aus dem Ablauf oben folgen zwei Regeln. Migrationen müssen sich wiederholen lassen, denn jeder Deploy und jeder Rollback führt die Migrationen seines Stands aus. EF Core wendet dabei nur an, was fehlt, und ein älteres Image stuft die Datenbank nie herunter. Außerdem müssen Migrationen abwärtsverträglich sein, weil nach einem Fehlschlag oder Rollback der alte Code gegen das neue Schema läuft. Eine neue Spalte kommt also zuerst dazu, und die alte fällt erst in einem späteren Deploy weg.

Scheitert eine Migration, wird nicht umgeschaltet, und die Datenbank kann halb migriert sein ([warum](service-internals.md#datenbank-und-migrationen)). Im Actions-Log steht nur, dass die Migration gescheitert ist. Ihre Ausgabe bleibt auf dem Server, weil sie Hosts und Benutzer nennen kann.

## Neuer Prozess

Jeder Prozess braucht einen Eintrag in `AppHost.cs` und einen Dienst in `deploy/compose.yml`. Stimmen die beiden Listen nicht überein, schlägt der CI-Job „Container images“ fehl.

Über den Anker `*app` erbt der Dienst die Härtung: ein schreibgeschütztes Dateisystem bis auf `/tmp`, keine Capabilities, keinen Rechtegewinn und eigene Grenzen für Prozesse, Speicher und CPU. Fehlen die Grenzen, `cap_drop: [ALL]` oder `no-new-privileges`, lehnt der Server die Datei ab. Ein Gerüst-Service ohne Aufgabe bekommt keinen Prozess, weder im AppHost noch hier. `SkeletonServicesTests` nennt die vier, die es heute gibt, und wird rot, sobald einer davon deployt wird.

Alle Services teilen sich den MySQL-Dienst `db`, jeder mit eigener Datenbank und eigenem Benutzer. Ein Service mit Datenbank bekommt deshalb einen eigenen Anker wie `x-planning`, nur er erreicht die Datenbank. Wie das aussieht, zeigt Schritt 7 von [Einen neuen Service anlegen](service-template.md#schritte).

Ein neuer Prozess bekommt keinen Eintrag `ports` ([Erreichbarkeit](#erreichbarkeit)).

## Erreichbarkeit

Von außen erreichbar ist nur der Web-Host, und nur über HTTPS. Er veröffentlicht als einziger Prozess einen Port, und zwar nur auf der Loopback-Adresse des Servers. Davor steht der Reverse-Proxy des Servers, der HTTPS beendet. Gateway, Services und Worker erreicht nur das Netz der App, das Gateway also nur über den Web-Host und nur mit den Routen, die der Web-Host weiterleitet. Die Datenbank veröffentlicht einen Port ebenfalls nur auf Loopback, für die Sicherungen des Servers. Der CI-Job „Container images“ prüft, dass nur `web` und `db` einen Port veröffentlichen und beide nur auf `127.0.0.1`.

Nach draußen kommt kein Prozess, der es nicht muss. Alle Prozesse hängen am Netz `inner`, die Services mit eigener Datenbank und die Datenbank zusätzlich an `data`. Beide sind `internal`: Wer nur dort hängt, erreicht weder das Internet noch die Adressen des Servers. Ein veröffentlichter Port braucht aber ein Netz, das nicht `internal` ist. Deshalb hängt der Web-Host allein zusätzlich an `default`, für seinen Port, und die Datenbank allein an `backend`, für den Port der Sicherungen. Wer selbst nach draußen rufen muss, hängt an `egress`, heute nur der Content-Worker für den KI-Anbieter ([KI-Zugang](architecture.md#ki-zugang)) und Identity für den Mail-Dienst ([System-Mails](tokens.md#system-mails)). Die Dienste des Servers selbst sperrt die Server-Plattform auch für diese Netze, bis auf HTTPS. Die CI prüft, dass jedes Netz `internal` ist außer diesen dreien, dass dort nur die genannten Dienste hängen und dass `web` nicht an `data` hängt. Ein neuer Dienst an `egress` kommt also auch in die Liste dieser Prüfung.

Hinter dem Proxy übernimmt der Web-Host Schema und Client-Adresse aus `X-Forwarded-Proto` und `X-Forwarded-For`, aber nur, wenn die Anfrage aus dem Netz der App kommt (`ForwardedHeaders:KnownNetworks`, setzt der Deploy). Von anderswo ignoriert er die Header, niemand kann sich also als Proxy ausgeben.

## Speicher

Jeder Container hat eine feste Speichergrenze ohne Swap (`mem_limit` und `memswap_limit`), die CI prüft das für jeden Dienst. Die Prozesse und der Broker haben je 256 MB und MySQL 1536 MB, davon 1 GB InnoDB-Cache. Zusammen sind das 4352 MB, und das liegt unter der Obergrenze von 6 GB für die ganze App. Den Rest brauchen Docker selbst und ein laufender Migrationsschritt.

Braucht ein Container mehr als seine Grenze, beendet der Kernel nur ihn, und Docker startet ihn neu. .NET kennt die Grenze und hält seinen Heap bei 75 % davon. Jeder Prozess schreibt beim Start `GC memory limit: <n> MiB` ins Log, bei 256 MB sind das 192 MiB. Braucht ein Prozess dauerhaft mehr, überschreibst du seine Grenze im Dienst. Die Summe muss dann weiter unter 6 GB bleiben.

### Verbrauch im Ruhebetrieb

Gemessen am 26.10.2026 mit Commit `c50cd86`, gut zehn Minuten nach dem Deploy und ohne Nutzer, zweimal im Abstand von drei Minuten mit `docker stats`. Die Werte änderten sich dazwischen um weniger als 1 MB, die Tabelle nennt den höheren. `docker stats` zählt den Speicher der Prozesse ohne den Dateicache, den der Kernel bei Bedarf freigibt.

| Container | Grenze | Verbrauch | Anteil |
|---|---:|---:|---:|
| `db` | 1536 MB | 573 MB | 37 % |
| `planning-api` | 256 MB | 64 MB | 25 % |
| `web` | 256 MB | 47 MB | 18 % |
| `gateway` | 256 MB | 31 MB | 12 % |
| `identity-api` | 256 MB | 29 MB | 11 % |
| `content-api` | 256 MB | 23 MB | 9 % |
| `assessment-api` | 256 MB | 22 MB | 9 % |
| `flashcards-api` | 256 MB | 22 MB | 9 % |
| `knowledge-api` | 256 MB | 22 MB | 9 % |
| `learningengine-api` | 256 MB | 22 MB | 9 % |
| `content-worker` | 256 MB | 15 MB | 6 % |
| `gamification-api` | 128 MB | 22 MB | 17 % |
| `analytics-api` | 128 MB | 22 MB | 17 % |
| `notifications-api` | 128 MB | 22 MB | 17 % |
| `tutor-api` | 128 MB | 22 MB | 17 % |
| `notifications-worker` | 128 MB | 15 MB | 12 % |
| Summe | 4736 MB | 975 MB | 21 % |

Kein Container kommt über 37 % seiner Grenze, [Q15](spec/quality.md#speicher-und-last) erlaubt 80 %. Planning braucht mehr als die anderen Services, weil es als einziger schon mit seiner Datenbank arbeitet. Die übrigen sind noch Gerüst ohne Fachcode. Der InnoDB-Cache von MySQL wächst mit den Daten bis auf 1 GB.

Der Server zeigt für die ganze App mehr, am selben Tag 3,4 GB, weil er Docker selbst und den Dateicache mitzählt. Den Cache gibt der Kernel frei, bevor er einen Prozess beendet.

### Hochrechnung auf 10 Prozesse

Im MVP laufen 10 Prozesse: die sieben Services Identity, Planning, Content, Knowledge, Assessment, Flashcards und LearningEngine, der Content-Worker, das Gateway und der Web-Host. Dazu kommen MySQL und der Broker. Tutor, Gamification, Analytics und Notifications gehören nicht zum MVP und fehlen deshalb in der Rechnung. Bis #595 liefen sie als Gerüst mit und stehen darum noch in den Messungen.

Gateway, Web-Host und MySQL zählen mit ihrem Messwert. Die sieben Services und der Content-Worker zählen je mit dem Wert von Planning, weil erst Planning mit seiner Datenbank arbeitet. Der Broker läuft seit #198 mit einer Grenze von 256 MB und brauchte kurz nach seinem ersten Deploy am 09.11.2026 mit fünf leeren Streams 7 MB.

| | Ruhebetrieb | Grenze |
|---|---:|---:|
| 7 Services und Content-Worker | 8 × 64 = 512 MB | 8 × 256 = 2048 MB |
| Gateway und Web-Host | 78 MB | 512 MB |
| MySQL | 573 MB | 1536 MB |
| Broker | 7 MB | 256 MB |
| Summe | 1170 MB | 4352 MB |

Bis zur Obergrenze von 6 GB bleiben 1792 MB. Davon braucht Docker selbst etwa 160 MB und ein laufender Migrationsschritt 256 MB, als Reserve bleiben also knapp 1,4 GB. Im Ruhebetrieb belegen die Prozesse gut ein Viertel ihrer Grenzen. Ein Service darf gut das Dreifache von Planning brauchen, bevor er die 80 % aus Q15 erreicht. Erneut gemessen wird unter Last (#243), nach dem siebten Service (#502) und vor dem Pilot (#576).

### Verbrauch unter Durchstich-Last

Gemessen am 12.11.2026 mit Commit `2f1d626`. Erst einmal im Leerlauf, dann alle 2 Sekunden über 90 Sekunden, während ein Testkonto drei Texte einfügte, sie analysieren ließ, drei Fragen beantwortete und Tagesplan und Mastery abrief. Die Tabelle nennt den Leerlauf und den höchsten Wert unter Last.

| Container | Grenze | Leerlauf | Unter Last | Anteil |
|---|---:|---:|---:|---:|
| `db` | 1536 MB | 689 MB | 690 MB | 45 % |
| `assessment-api` | 256 MB | 119 MB | 123 MB | 48 % |
| `planning-api` | 256 MB | 111 MB | 115 MB | 45 % |
| `content-api` | 256 MB | 111 MB | 112 MB | 44 % |
| `learningengine-api` | 256 MB | 108 MB | 111 MB | 43 % |
| `knowledge-api` | 256 MB | 105 MB | 110 MB | 43 % |
| `content-worker` | 256 MB | 95 MB | 103 MB | 40 % |
| `identity-api` | 256 MB | 89 MB | 95 MB | 37 % |
| `web` | 256 MB | 64 MB | 65 MB | 25 % |
| `gateway` | 256 MB | 45 MB | 46 MB | 18 % |
| `flashcards-api` | 256 MB | 30 MB | 30 MB | 12 % |
| `nats` | 256 MB | 9 MB | 10 MB | 4 % |
| `gamification-api`, `analytics-api`, `notifications-api`, `tutor-api` | je 128 MB | je 29 MB | je 29 MB | 23 % |
| `notifications-worker` | 128 MB | 16 MB | 16 MB | 12 % |
| Summe | 4992 MB | 1705 MB | 1741 MB | 35 % |

Jeder Container hat eine eigene Grenze, keiner kommt über 48 % davon, Q15 erlaubt 80 %. Die Last ändert wenig, weil die Analyse mit dem Test-Double läuft und kaum Speicher braucht. Die echte KI ändert daran nichts Wesentliches, der Worker wartet dann nur länger auf Antworten. Das Lesen einer Datei läuft seit #318 in einem eigenen Prozess im Container des Workers, der seinen eigenen, kleineren Heap hat.

Was sich seit dem 26.10. geändert hat: Ein Service mit Fachcode, Datenbank und Broker braucht im Leerlauf 90 bis 120 MB statt der 64 MB von Planning damals. Die Gerüste ohne Fachcode bleiben bei knapp 30 MB. Für die Hochrechnung gilt deshalb 120 MB je Service:

| | Unter Last | Grenze |
|---|---:|---:|
| 7 Services und Content-Worker | 8 × 120 = 960 MB | 8 × 256 = 2048 MB |
| Gateway und Web-Host | 111 MB | 512 MB |
| MySQL | 690 MB | 1536 MB |
| Broker | 10 MB | 256 MB |
| Summe | 1771 MB | 4352 MB |

Auf einem Server mit 4 GB blieben neben den 10 MVP-Prozessen etwa 2,3 GB für Betriebssystem, Docker und Dateicache, ohne dass Swap gebraucht wird. Die Grenzen zusammen liegen mit 4352 MB über 4 GB. Sie sind Deckel, keine Reservierung, und kein Prozess kommt im Betrieb auch nur in die Nähe. Ein neuer Service bekommt die Grenze von 256 MB, bis eine Messung mehr verlangt.

### Verbrauch unter Last mit großen Dateien und mehreren Sessions

Gemessen am 22.12.2026 mit Commit `cc57dc4d`, zweimal nacheinander mit simulierter KI. Erst Dokumente an der Obergrenze (#321): ein PDF mit 100 Seiten und 20 MB allein, dann zwei und drei große Dokumente gleichzeitig. Danach eine bis fünf Sessions gleichzeitig, zuletzt fünf Sessions neben laufenden Analysen (#415). Die Tabelle nennt je Container den höchsten Wert, ohne den Dateicache, den der Kernel bei Bedarf freigibt.

| Container | Grenze | Große Dokumente | Sessions und Analysen | Anteil |
|---|---:|---:|---:|---:|
| `content-worker` | 256 MB | 192 MB | 202 MB | 79 % |
| `content-api` | 256 MB | 147 MB | 157 MB | 61 % |
| `planning-api` | 256 MB | 143 MB | 156 MB | 61 % |
| `assessment-api` | 256 MB | 140 MB | 153 MB | 60 % |
| `knowledge-api` | 256 MB | 125 MB | 136 MB | 53 % |
| `learningengine-api` | 256 MB | 110 MB | 132 MB | 52 % |
| `identity-api` | 256 MB | 103 MB | 113 MB | 44 % |
| `db` | 1536 MB | 635 MB | 661 MB | 43 % |
| `web` | 256 MB | 86 MB | 93 MB | 36 % |
| `gateway` | 256 MB | 55 MB | 64 MB | 25 % |
| `flashcards-api` | 256 MB | 29 MB | 29 MB | 11 % |
| `nats` | 256 MB | 13 MB | 17 MB | 7 % |
| Summe aller Container | 4992 MB | 1918 MB | 2067 MB | 41 % |

Die Summe enthält auch die fünf Gerüst-Prozesse und zählt alle Spitzen zusammen, auch wenn sie nicht gleichzeitig auftraten. Kein Container wurde wegen Speichermangels beendet. Der Content-Worker liegt knapp unter den 80 % aus Q15, mehr gleichzeitige Analysen brauchen also eine höhere Grenze.

Das PDF mit 100 Seiten war nach 9,7 s fertig, drei große Dokumente gleichzeitig nach höchstens 14,8 s. Das ist nur die Zeit ohne KI: Wie lange ein Dokument mit der echten KI braucht (Q5), zeigt erst der Referenzlauf (#309).

Neben den Analysen beantwortete die App 271 Aktionen aus fünf Sessions ohne Fehler, die Hälfte in 80 ms, 95 % in 144 ms, die langsamste in 234 ms.

## Health

Jeder Prozess mit HTTP meldet `/alive` (der Prozess lebt) und `/health` (er ist bereit). Services aus der Vorlage sind erst bereit, wenn sie ihre eigene Datenbank erreichen und sich nach dem Start aufgewärmt haben ([Aufbau eines Service](service-internals.md#health)). Außerhalb von Development antworten beide nur auf dem internen Port 8081, den nur der Container selbst und das Netz der App erreichen. Auf dem App-Port 8080 gibt es für beide Pfade 404, bei Services mit Token-Prüfung ohne Token 401. Das gilt auch mit einem gefälschten Header `Host: …:8081`, denn es zählt der Port, auf dem die Verbindung ankommt. Die Antwort ist nur `Healthy`, `Degraded` oder `Unhealthy`, ohne Namen der Checks und ohne Fehlermeldungen.

Docker fragt `/health` alle 30 Sekunden ab, beim Start alle 2 Sekunden. Das läuft per bash, weil die Images kein curl haben. Der Deploy wartet, bis alle Container healthy sind, und wird einer es nicht, läuft wieder der vorherige Stand. Worker haben kein HTTP und deshalb keinen Health-Check. Für sie zählt, dass sie laufen und nicht neu starten.
