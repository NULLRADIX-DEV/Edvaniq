# Löschen von Dokument, Lernziel und Konto

Löscht jemand ein Dokument, ein Lernziel oder sein Konto, liegen die Daten dazu in bis zu sieben Datenbanken. Sie müssen überall verschwinden, obwohl kein Service in die Datenbank eines anderen greift und kein Ereignis eine Antwort hat ([Service-Regeln](../architecture.md#service-regeln)). Hier steht, was jeder Service löscht, wie er davon erfährt und woran man merkt, dass er fertig ist. Was davon noch gebaut wird, steht am Ende bei den [Issues](#umsetzung).

## Was wo gelöscht wird

| Service | Dokument | Lernziel | Konto |
|---|---|---|---|
| Identity | nichts | nichts | Konto, offene Links und Mails |
| Planning | erledigte und geplante Blöcke weggefallener Themen, eine laufende Session darauf endet | Lernziel, erledigte und geplante Blöcke, Sessions mit ihrer Wiederholung, Verweise auf Themen | alles, auch das Tagesbudget |
| Content | Datei, Seiten, Abschnitte, KI-Antworten, Zusammenfassungen und Kartenaufträge, die es nutzen, und die Fragenpools, die nur darauf beruhen, bei einem Lerntext auch sein Eintrag im Themengerüst (`Lesson`) | alle Dokumente des Lernziels wie links, Themengerüste, Demo-Eintrag | alles |
| Knowledge | Abschnitte, Kernbegriffe und Themen nach der [Regel unten](#themen-und-lernstand) | alle Themen, auch selbst angelegte | alles |
| Assessment | Fragen des Dokuments mit ihren Versuchen, Quizze weggefallener Themen | alle Fragen, Versuche und Quizze | alles |
| Flashcards | erzeugte Karten und Karten aus falschen Antworten zum Dokument mit ihrem Verlauf, [eigene Karten](#eigene-karten) nur auf Wunsch | erzeugte Karten, eigene nur auf Wunsch | alles, auch eigene Karten |
| LearningEngine | Lern-Nachweise, Übertrag, Einführung und gemeldete Items weggefallener Themen | dasselbe für alle Themen des Lernziels | alles |

Ein Konto löscht nicht nur sein Nutzer. Fehlt die Freigabe 30 Tage lang oder meldet sich 12 Monate niemand an, geht es auf demselben Weg ([Ungenutzte Konten](../tokens.md#ungenutzte-konten)).

Zwei Dinge überleben ein Dokument oder Lernziel in Content. Die verbrauchten Seiten und Generierungen bleiben bis zur Kontolöschung, sonst setzte Löschen und neu Hochladen das Tageslimit zurück. Die KI-Kosten gehen wie immer nach 14 Tagen in Tagessummen ohne Nutzer und Dokument auf. Inhalte stehen in beidem nicht.

## Konten ohne erreichbare Adresse

Vor dem Löschen eines ungenutzten Kontos oder eines Kontos ohne Freigabe steht eine Mail. Gibt es die Adresse nicht mehr, käme sie nie an, und das Konto bliebe für immer. Deshalb löscht Identity es auch ohne Mail, wenn der Mail-Dienst die Adresse an mindestens drei Tagen über mindestens 30 Tage dauerhaft abgelehnt hat, ein ungenutztes Konto außerdem erst nach 15 Monaten.

Ein Ausfall darf nie wie eine tote Adresse aussehen. Es zählt nur die Ablehnung des Empfängers, kein Timeout, keine abgelehnte Anmeldung und kein Netzfehler, und nur, wenn zur selben Zeit eine Mail an ein anderes Konto hinausging. Die letzte Ablehnung darf höchstens einen Tag alt sein. Ohne Mail-Dienst wird also nichts davon gelöscht. Gehen kaum andere Mails hinaus, bleibt ein solches Konto länger liegen.

Manche Mail-Dienste nehmen jede Mail an und melden erst später, dass sie unzustellbar war. Das sieht Identity nicht: Die Ankündigung gilt als verschickt, und das Konto geht nach der normalen Frist.

## Themen und Lernstand

Knowledge entscheidet, welche Themen mit einem Dokument wegfallen (`DocumentRemoval`). Ein Thema geht, wenn es Abschnitte des Dokuments hatte oder aus seiner Analyse stammt, kein anderes Dokument mehr Abschnitte dazu hat und kein Unterthema bleibt.

Bleibt ein Thema, bleibt auch sein Lernstand unverändert. Die Mastery sagt, was jemand kann, und das ändert sich nicht, wenn ein Skript verschwindet. Fällt das Thema weg, wird sein Lernstand endgültig gelöscht. Kommt dasselbe Dokument später noch einmal, entstehen neue Themen, und der Lernstand beginnt von vorn. Die Warnung vor dem Löschen sagt das.

Weil sich das nicht zurücknehmen lässt, löscht LearningEngine nur Themen, die Knowledge ausdrücklich als gelöscht nennt. Dass ein Thema in einem `TopicsChanged` fehlt, reicht nicht, denn das kann vier Gründe haben:

- Es fiel mit einem Dokument weg.
- Sein Lernziel wurde gelöscht.
- Es ist in ein anderes Lernziel umgezogen. Das `TopicsChanged` des alten Lernziels nennt es dann nicht mehr und kann vor dem des neuen ankommen.
- Knowledge läuft nach einem Restore mit einem älteren Stand, der das Thema noch nicht kennt.

Nur in den ersten beiden Fällen soll der Lernstand weg. `TopicsChanged` bekommt dafür das optionale Feld `deletedTopics` ([Ereigniskatalog](../spec/events.md#felder)). Fehlt ein Thema, ohne dort zu stehen, verschwindet es nur aus den Listen, und seine Nachweise und Fragen bleiben liegen. Ein alter oder unvollständiger Stand löscht also nie einen Lernstand. Aus demselben Grund räumt LearningEngine Nachweise, deren Thema schon vor #543 wegfiel, nicht nachträglich auf: An einem unbekannten Thema sieht es nicht, welcher der vier Gründe zutrifft. Diese Nachweise sind nirgends zu sehen und gehen mit ihrer Frist, ein daraus berechneter Übertrag mit dem Konto. Ausgeblendete Themen stehen in `hiddenTopicIds` und gelten nicht als weg.

Die Listen in `TopicsChanged` beschreiben einen Stand, `deletedTopics` dagegen etwas, das passiert ist. Ein Empfänger wertet das Feld deshalb auch in einer Nachricht aus, deren Stand schon überholt ist. Das ist sicher, weil Knowledge die ID eines gelöschten Themas nie wieder vergibt.

Eine Karte kann ihr Thema wechseln und deshalb Antworten unter zwei Themen haben. Wurde sie gemeldet und fällt das Thema ihrer Meldung weg, bleibt die Meldung, solange es unter einem anderen Thema noch Nachweise zu ihr gibt. Sonst zählten die Antworten dort wieder. Fällt auch das letzte dieser Themen weg, geht die Meldung mit.

## Eigene Karten

Erzeugte Karten gehen mit ihrem Dokument oder Thema, ebenso Karten, die der Nutzer aus einer falschen Antwort gespeichert hat. Das gilt auch, wenn er ihren Text geändert hat. Eigene Karten hat jemand von Hand geschrieben, deshalb fragt die App vor dem Löschen eines Dokuments oder Lernziels, ob sie auch weg sollen. Voreingestellt ist „behalten“.

Damit die App vorher weiß, ob sie fragen muss, nennt Knowledge auf Anfrage die Themen, die mit einem Dokument wegfielen, nach derselben Regel wie beim Löschen. Bei einem Lernziel sind das alle seine Themen. Flashcards nennt die Zahl der eigenen Karten zu diesen Themen, und der Client führt beides zusammen. Gibt es keine, entfällt die Frage. Antwortet einer der beiden Services nicht, entfällt sie ebenfalls, und die Karten bleiben. Beim Lernziel sagt die Warnung das auch.

Die Wahl reist mit der Löschung mit. Bei einem Dokument steht sie im optionalen Feld `deleteOwnCards` von `DocumentDeleted`, bei einem Lernziel im Merker von Planning. Beide Wege führen zu Knowledge, das als einziger Service sicher weiß, welche Themen wirklich wegfallen. Knowledge schreibt sie zu jedem Thema in `deletedTopics`, und dort liest Flashcards sie.

Im Zweifel bleiben die Karten. Fehlt die Angabe, wird nichts gelöscht. Bleibt ein Thema doch, weil inzwischen anderes Material dazukam, steht es nicht in `deletedTopics`. Kommt die Antwort auf das Löschen beim Client nicht an, ist die Löschung samt Wahl entweder gespeichert oder gar nicht passiert, und ein zweiter Versuch ändert die erste Wahl nicht. Eine doppelt zugestellte Nachricht findet nichts mehr zu löschen. Nennt eine zweite Nachricht zum selben Thema eine andere Wahl, gilt in Flashcards die erste. Schreibt jemand genau während der Löschung eine Karte zu dem Thema, bleibt sie ebenfalls.

Behaltene Karten stehen in der Kartenübersicht in einer eigenen Gruppe ohne Thema. Dort lassen sie sich einzeln oder alle auf einmal einem anderen Thema zuordnen. Bis dahin pausieren sie, weil Tagesplan und Mastery am Thema hängen. Ihr Verlauf bleibt und gilt nach der Zuordnung weiter.

## Lernziel löschen

Ein Lernziel gehört Planning, seine Daten liegen aber vor allem bei Content und Knowledge. Ein Ereignis von Planning an beide ist ausgeschlossen: Planning hört schon auf sie, das ergäbe einen Kreis (Regel 6). Content und Knowledge fragen deshalb nach.

1. Planning löscht das Lernziel mit Blöcken und Sessions und schreibt im selben Speichern einen Merker. Ab da fehlt es in Plan und Listen. Ein zweites Löschen ändert nichts und ist kein Fehler.
2. Content und Knowledge fragen Planning alle 30 Sekunden nach neuen Merkern, so wie Content heute Knowledge nach den Themen einer Analyse fragt. Ist Planning nicht erreichbar, fragen sie in der nächsten Runde wieder.

   Die Abfrage ist `GET /internal/deleted-learning-goals?since=<UTC>`. Sie nennt je Merker `id`, `userId`, `deletedAt`, `deleteOwnCards` und mit `confirmed`, ob der fragende Service die Löschung schon bestätigt hat. Unbestätigte Lernziele stehen immer darin, egal wie alt sie sind. `deletedAt` entsteht kurz vor dem Speichern, ein Merker kann also erst sichtbar werden, wenn schon ein späterer Zeitpunkt abgefragt ist. Deshalb geht jede Abfrage 5 Minuten hinter die letzte zurück, und ein Merker, der doppelt ankommt, ändert nichts.

   Gelöscht ist nur, was in der Antwort steht. Ein Lernziel, das nie existiert hat, fehlt darin genauso wie eines, das es noch gibt, und irgendwann fehlt auch ein gelöschtes wieder. Die Abfragen nach einem einzelnen Lernziel antworten in beiden Fällen, nie angelegt und gelöscht, mit 404. Content und Knowledge löschen deshalb nie, weil ein Lernziel fehlt oder 404 kommt.
3. Content löscht die Dokumente des Lernziels auf demselben Weg wie ein einzelnes und schickt für jedes `DocumentDeleted` mit der Wahl zu eigenen Karten. Danach gehen Kartenaufträge, Themengerüste und Demo-Eintrag.
4. Knowledge löscht alle Themen des Lernziels und schickt ein `TopicsChanged` mit leeren Listen und allen Themen in `deletedTopics`. Es fragt selbst bei Planning, statt auf Content zu warten, weil ein Lernziel auch Themen ohne Dokument haben kann.
5. Planning, Assessment, Flashcards und LearningEngine räumen auf, sobald diese Ereignisse ankommen.

Content und Knowledge merken sich das gelöschte Lernziel und sehen kurz danach noch einmal nach. So bleibt auch von einem Upload nichts übrig, der genau während des Löschens lief.

Das Standard-Lernziel hat eine ID, die sich aus der Nutzer-ID ergibt, und das erste echte Lernziel übernimmt sie. Nach dem Löschen entstünde dieselbe ID noch einmal, und der Merker träfe das neue Lernziel. In die Berechnung kommt deshalb ein Zähler, der mit jedem Löschen des Standard-Lernziels steigt.

Verworfen haben wir zwei Alternativen. Der Client könnte die Services nacheinander aufrufen, aber dann bliebe die Löschung auf halbem Weg stehen, wenn jemand den Browser schließt. Ein Ereignis `LearningGoalDeleted` wäre das zehnte im Katalog und bräuchte den Kreis.

## Merker

Ein Ereignis kann ankommen, nachdem die Daten dazu schon gelöscht sind, etwa eine Antwort zu einem weggefallenen Thema. Ohne Gedächtnis legte der Empfänger sie wieder an. Jeder Service merkt sich deshalb, was er gelöscht hat.

| Merker | Wo | Was drinsteht | Wie lange |
|---|---|---|---|
| gelöschter Nutzer (`DeletedUser`) | jeder Service mit Messaging | Hash der Nutzer-ID, Zeitpunkt | 30 Tage |
| Vorgang einer Kontolöschung (`DeletionOperation`) | Identity | Nutzer-ID bis zur letzten Bestätigung, Hash, Zeitpunkte, Stand je Service | bis 30 Tage nach der letzten Bestätigung |
| gelöschtes Dokument (`DeletedDocument`) | Knowledge, Assessment, Flashcards | Dokument-ID, Nutzer-ID, Zeitpunkt | bis zur Kontolöschung |
| Entscheidung des Teams zu einer Meldung (`ReportDecision`) | Assessment, Content, Flashcards | Item-ID, Nutzer-ID, Entscheidung, Meldegrund, Zeitpunkte, in Flashcards auch Frage-ID und Dokument-ID | 30 Tage nach der Entscheidung. Hat das Team in Flashcards eine Karte aus einer falsch beantworteten Frage gelöscht, bleibt der Eintrag ohne Meldegrund und Zeitpunkte bis zur Löschung des Dokuments |
| gelöschtes Lernziel | Planning, Content, Knowledge | Lernziel-ID, Nutzer-ID, Zeitpunkt, die Wahl zu eigenen Karten, bei Planning dazu der Stand der Bestätigungen | 30 Tage, bei Planning 30 Tage ab der letzten Bestätigung |
| gelöschtes Thema | LearningEngine, Flashcards | Themen-ID, Nutzer-ID, Zeitpunkt | 30 Tage |

Der Broker hält eine Nachricht höchstens 7 Tage (`StreamMaxAge`). 30 Tage liegen mit Abstand darüber und sind auch das Ziel für Sicherungen (Q26). Eine offene Meldung hat keine Frist, sie steht am Item und bleibt, bis das Team entscheidet oder das Item gelöscht wird. Namen, Texte oder Antworten stehen in keinem Merker. Alle Merker mit Nutzer-ID sind Daten des Nutzers (`IOwnedByUser`) und gehen mit dem Konto, nur der Vorgang in Identity behält sie bis zur letzten Bestätigung. Übrig bleibt dann der Hash in `DeletedUser` und im Vorgang, bis auch er abläuft.

## Gesendete Ereignisse

Die Ereignisse, die vor der Löschung hinausgingen, löscht niemand eigens. Sie tragen aber Inhalte: `DocumentAnalyzed` und `TopicsChanged` Themen, `ItemsGenerated` Fragen und Karten, und fast alle die Nutzer-ID. Sie verschwinden mit ihrer Frist, in der Outbox des Senders 6 Tage nach dem Senden, im Stream des Brokers nach 7 ([Aufbewahrung](outbox.md#aufbewahrung)). Diese Frist nennt der Datenschutzhinweis. Die Einträge der Inbox bleiben länger, enthalten aber nichts vom Nutzer.

## Bestätigung

Ein Ereignis kennt keine Antwort ([Regeln für Ereignisse](../spec/events.md#regeln-für-ereignisse)). Wer eine Löschung ausgelöst hat, fragt deshalb nach, ob sie erledigt ist. Eine Abfrage lässt sich beliebig oft wiederholen, doppelte Bestätigungen können also keinen Schaden anrichten.

Bei einem Konto führt Identity je Löschung einen Vorgang mit dem Stand jedes Service. Er entsteht im selben Speichern wie `UserDeleted`. Solange er offen ist, fragt Identity jede Minute die Services, deren Bestätigung fehlt. Bestätigt hat ein Service erst, wenn er den Nutzer als gelöscht kennt und schon ein zweites Mal nach Resten gesehen hat. Keine Antwort oder ein Fehler zählt nie als Bestätigung, und ein Service, der hängt, hält die anderen nicht auf.

Die Abfrage ist `GET /internal/deleted-users/{hash}` mit dem Hash aus `DeletedUser`, sie antwortet mit `deletedAt` und `swept`. Die Nutzer-ID steht so in keiner Adresse und damit in keinem Log. Welche Services Identity fragt, steht in seiner `appsettings.json` unter `Deletion:Services`. Fehlt dort einer, der `UserDeleted` behandelt, wird `DeletionServicesTests` rot.

Eine Bestätigung bleibt, auch wenn der Service den Nutzer nach 30 Tagen wieder vergisst, während der Vorgang wegen eines anderen noch offen ist. Fehlt eine nach einer Stunde, schickt Identity `UserDeleted` erneut, danach alle 6 Stunden. Haben nicht alle innerhalb von 24 Stunden bestätigt (Q28), gibt es einen Alarm. Den Stand zeigt der Befehl [`deletions list`](../tokens.md#stand-der-löschungen).

Mit der letzten Bestätigung verschwindet die Nutzer-ID aus dem Vorgang. Der Hash und die Zeitpunkte bleiben noch 30 Tage, so lange wie eine Sicherung höchstens leben soll. Nach einem Restore lässt sich damit erkennen, welche Konten noch einmal gelöscht werden müssen (#546). Danach löscht Identity den ganzen Vorgang.

Bei einem Lernziel ist es umgekehrt: Content und Knowledge melden Planning, dass sie fertig sind. Sie fragen dort ohnehin alle 30 Sekunden nach gelöschten Lernzielen, und Planning müsste sonst beide Services kennen und zurückfragen. Bei einem Konto geht das nicht so, weil die Services davon nur per Ereignis erfahren und Identity sonst nie ansprechen.

Bestätigt wird mit `PUT /internal/deleted-learning-goals/{id}/confirmation`. Welcher Service bestätigt, sagt nur sein Token, keiner kann es für den anderen tun. Der Aufruf lässt sich wiederholen, es zählt der erste. Ein Service ruft ihn erst auf, wenn das zweite Nachsehen gespeichert ist und Planning das Lernziel noch als unbestätigt nennt. Nimmt Planning den Aufruf nicht an, versucht er es in der nächsten Runde wieder. Fehlt einem Service der eigene Merker, legt er ihn neu an, sieht noch einmal nach und bestätigt danach.

Eine Antwort nennt höchstens 500 Lernziele, die unbestätigten zuerst und darunter die ältesten. Sind es mehr, rücken die übrigen nach, sobald ältere bestätigt sind. Fehlt eine Bestätigung nach 24 Stunden, gibt es wie bei einem Konto einen Alarm. Blieben 500 Löschungen dauerhaft offen, kämen neuere nicht mehr an die Reihe. Der Alarm kommt lange vorher. Den Stand zeigt `dotnet Edvaniq.Services.Planning.Api.dll deletions list`, je Lernziel mit `open` oder `confirmed` für beide Services und ohne den Nutzer.

Für ein einzelnes Dokument und für die Empfänger hinter Content und Knowledge gibt es keinen eigenen Vorgang. Dort reichen Inbox und Log als Nachweis, und ein Consumer, der an einer Nachricht hängen bleibt, macht den Health-Check seines Service rot ([Wenn ein Ereignis dauerhaft scheitert](../service-internals.md#wenn-ein-ereignis-dauerhaft-scheitert)).

Für diese Aufrufe brauchen außer Content auch Knowledge, Planning und Identity ein internes Token ([Interne Tokens](../tokens.md#interne-tokens)). Identity stellt sich seines selbst aus.

## Sicherungen

Eine Sicherung kennt nur, was bis zu ihrem Zeitpunkt passiert ist. Wird sie eingespielt, sind Daten wieder da, die danach gelöscht wurden. Deshalb gilt: Nach einem Restore werden alle Löschungen seit der Sicherung wiederholt, bevor die App wieder für Nutzer erreichbar ist. Das gilt für Konten, Lernziele und Dokumente gleich. Dafür gibt es den Befehl [`deletions repeat`](../service-internals.md#löschungen-nachholen). Endgültig weg ist etwas Gelöschtes erst, wenn die letzte Sicherung damit abgelaufen ist. Ziel sind höchstens 30 Tage (Q26). Heute dauert es länger, vor echten Nutzern muss die Frist stimmen (#227, #545).

## Umsetzung

| Issue | Was es aus diesem Konzept umsetzt |
|---|---|
| #498 | Flashcards: erzeugte Karten gehen mit ihrem Dokument, Merker für gelöschte Dokumente |
| #499 | Flashcards: Karten zu gelöschten Themen, eigene Karten nach `deletedTopics`, Merker für gelöschte Themen |
| #519 | Der Weg über Planning, Content und Knowledge |
| #522 | Warnung und Frage zu eigenen Karten beim Lernziel. Im Datenschutzhinweis kommt „oder sein Lernziel“ zum Satz über weggefallene Themen dazu. |
| #533 | Warnung mit dem Hinweis auf den Lernstand beim Dokument |
| #535 | Vorgang mit Stand je Service, Wiederholung und Alarm nach 24 Stunden für ein Konto |
| #539 | Planning: Lernziel, Blöcke und Sessions, Merker, Zähler in der ID des Standard-Lernziels |
| #540 | Content: Dokumente, Themengerüste und Demo-Eintrag des Lernziels, `deleteOwnCards`, Merker |
| #541 | Knowledge: Themen des Lernziels, `deletedTopics`, Merker |
| #542 | Assessment: Lernziel über die bestehenden Ereignisse. Fragen weggefallener Themen löscht es nach `deletedTopics`, nicht nach dem Fehlen im Stand. |
| #543 | LearningEngine: Lern-Nachweise, Übertrag, Einführung und gemeldete Items weggefallener Themen |
| #1220 | Frage zu eigenen Karten beim Dokument |

LearningEngine muss nach dem Löschen nichts neu berechnen, denn die Mastery entsteht bei jeder Abfrage aus den Nachweisen. `DeletedTopicTests` prüft auch, dass ein Umzug, ein älterer Stand und ein ausgeblendetes Thema nichts löschen.

In keinem dieser Issues stehen bisher:

- die Vorschau in Knowledge, welche Themen mit einem Dokument wegfielen, und die Zahl eigener Karten je Thema in Flashcards
- die Gruppe der Karten ohne Thema mit Pause und Zuordnung, im Service und in der Oberfläche
- der Stand der Bestätigungen je Lernziel in Planning, mit Wiederholung und Alarm wie beim Konto
- interne Clients für Knowledge und Planning
