# Verfahren für Spaced Repetition

Wer eine Karte bewertet, soll sie wiedersehen, kurz bevor er sie vergisst. Wann das ist, berechnet ein Verfahren aus den bisherigen Bewertungen. Gesucht war ein etabliertes Verfahren mit freier Lizenz, das unsere vier Stufen Nochmal, Schwer, Gut und Leicht kennt. Ein eigenes Vergessensmodell bauen wir nicht.

## Entscheidung

Flashcards nutzt FSRS-6 mit den Standardparametern und einer angestrebten Erinnerungsquote von 90 %. Das Verfahren merkt sich je Karte die Stabilität (nach wie vielen Tagen die Quote auf 90 % gefallen ist), die Schwierigkeit und den Lerntag der letzten Bewertung. Seine vier Stufen Again, Hard, Good und Easy sind genau unsere.

Die Rechnung steckt in `Fsrs` in `Edvaniq.Services.Flashcards.Domain`. Portiert ist sie aus [`py-fsrs`](https://github.com/open-spaced-repetition/py-fsrs) 6.3.4, Commit `cb8b14e5157d14e7f8e448be2e5cbb933197ff6c`, aus derselben Version stammen die Standardparameter. `py-fsrs` steht unter MIT, der Lizenztext liegt als `py-fsrs.LICENSE.txt` neben dem Code und in der Ausgabe des Builds.

Fertige .NET-Pakete gibt es unter MIT. `Fsrs.Sharp` und `FSRS.Core` sind aber jung und stammen im Wesentlichen von einer Person, `PenCsharpener.FsrsSharp` setzt .NET 11 voraus. Für eine Rechnung ohne weitere Abhängigkeiten ist eigener Code mit Tests gegen das Original das kleinere Risiko.

## Warum nicht SM-2

SM-2 ist einfacher, passt aber schlechter:

- Es kennt sechs Noten von 0 bis 5, die Zuordnung zu unseren vier Stufen müssten wir selbst festlegen.
- Das erste Intervall ist immer ein Tag. Eine neue Karte käme nach Nochmal also genauso früh wieder wie nach Leicht, und das widerspricht A43 in den [Akzeptanzkriterien](../spec/acceptance.md).
- Geprüft wurden die Seiten zum [Algorithmus](https://super-memory.com/english/ol/sm2.htm) und zum [Quellcode](https://super-memory.com/english/ol/sm2source.htm) auf super-memory.com. Eine Lizenzangabe haben wir dort nicht gefunden.

So viele Tage liegen bis zur nächsten Wiederholung, wenn jede Karte pünktlich drankommt. Bei SM-2 stehen Nochmal, Schwer, Gut und Leicht hier für die Noten 1, 3, 4 und 5.

| Bewertungen | FSRS-6 | SM-2 |
|---|---|---|
| neue Karte: Nochmal / Schwer / Gut / Leicht | 1 / 1 / 2 / 8 | 1 / 1 / 1 / 1 |
| fünfmal Gut | 2, 11, 46, 163, 497 | 1, 6, 15, 38, 95 |
| Gut, Gut, Gut, Nochmal, Gut, Gut | 2, 11, 46, 3, 8, 19 | 1, 6, 15, 1, 6, 15 |

## Nachweis

Die Werte in `FsrsTests` hat `py-fsrs` in der genannten Version ausgegeben, nicht unsere Portierung. Verglichen werden Stabilität, Schwierigkeit und Intervall nach jeder Bewertung, auch wenn eine Karte vor ihrem Termin, lange danach oder mehrmals am selben Tag bewertet wird. Wer auf eine neuere Version von `py-fsrs` wechselt, erzeugt die Werte mit ihr neu und passt Version und Commit hier und im Code an.

## Grenzen

`Fsrs` hat keine eigene Uhr und rechnet in ganzen Lerntagen. Welcher Lerntag gerade ist, sagt nur `StudyDay` mit der Tagesgrenze 04:00 Uhr. Das Original zählt stattdessen volle 24 Stunden.

Weggelassen sind die Lernschritte von wenigen Minuten, die zufällige Streuung der Termine und der Optimierer, der die Parameter an einen Nutzer anpasst. Alle Nutzer lernen mit denselben Parametern.

Die Intervalle wachsen schnell. Den Deckel bis zur Prüfung setzt `Card.Review` auf das fertige Intervall (#441). Die nächste Bewertung rechnet mit den Tagen, die wirklich vergangen sind, ein gekürztes Intervall verfälscht sie also nicht.

## Nochmal

Nach Nochmal bleibt eine Karte am selben Lerntag fällig und kommt in derselben Wiederholung noch einmal. `Fsrs` nennt mindestens einen Tag, deshalb setzt `Card.Review` den Termin hier selbst. Bricht der Nutzer vorher ab, ist die Karte an den Tagen danach weiter fällig. Bewertet er sie am selben Lerntag noch mit Schwer, Gut oder Leicht, kommt sie frühestens am nächsten Lerntag wieder.
