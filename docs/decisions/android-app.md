# Android-App mit gemeinsamer UI

Die Seiten von Edvaniq entstehen einmal in `Client.UI`. Im Browser hostet sie `Edvaniq.Web.Client`, auf dem Smartphone die App `Edvaniq.App` (MAUI Blazor Hybrid). Die beiden Hosts enthalten keine eigenen Komponenten, und `Client.UI`, `Client.Core` und `Client.DesignSystem` kennen keinen der beiden, weder als Projekt noch über ein Paket für WebAssembly oder MAUI. Das prüft `SharedViewsTests` in den Architekturtests. Für Android war das bisher nur eine Annahme, denn die CI baut die App nicht, und auf einem echten Gerät lief sie noch nie. Ein Spike mit einer Zeitbox von einem Tag sollte zeigen, ob ein Debug-Build auf einem echten Gerät startet und die Shell zeigt. Login, Signierung und Verteilung gehörten nicht dazu.

## Ergebnis

Die App startet als Debug-Build auf einem OnePlus CPH2747 mit Android 16 (API 36) und zeigt die Shell aus `Client.UI` mit Kopfzeile, Menü und Fußzeile. Auch der Ping auf der Seite `/systemstatus` läuft aus der App bis in die Datenbank von Planning und zurück. Am Code war dafür nichts zu ändern. Weil Android SDK und JDK schon mit Visual Studio installiert waren, lief die App nach etwa zehn Minuten. Die gemeinsame UI trägt also auch auf Android, und eine spätere Test-APK baut auf demselben Projekt auf.

## Die App auf ein Gerät bringen

Du brauchst das .NET SDK aus `global.json` mit den Workloads für MAUI und Android, ein Android SDK mit der Plattform 36 und ein JDK 21. Am einfachsten kommt alles mit Visual Studio und der Workload „.NET Multi-Platform App UI“. Der Build findet SDK und JDK dann von selbst.

Am Gerät schaltest du in den Entwickleroptionen das USB-Debugging ein, verbindest es per USB und erlaubst dem Rechner den Zugriff. `adb devices` listet es dann als `device`. `adb` liegt im Android SDK unter `platform-tools` und steht nicht von selbst im `PATH`. Danach baut, installiert und startet ein Befehl die App:

```
dotnet build src/Clients/Edvaniq.App/Edvaniq.App.csproj -t:Run -f net10.0-android
```

Der Build signiert die APK mit dem Debug-Schlüssel des SDK, eine eigene Signierung braucht es dafür nicht. Der erste Lauf dauert etwa zwei Minuten.

## Signiertes Bundle für den Play Store

Nach jedem grünen Deploy baut der Workflow „Android bundle“ aus demselben Commit eine signierte AAB. Sie heißt `edvaniq-1.0.<Nummer>.aab`, der Link steht in der Zusammenfassung des Laufs, und nach 90 Tagen verschwindet sie. Nach einem Rollback entsteht keine. Willst du ein Bundle ohne Deploy, startest du den Workflow auf `main` von Hand. „commit“ bleibt leer für den aktuellen Stand.

Der Play Store nimmt jeden Versionscode nur einmal. Der Workflow nimmt dafür die Nummer seines Laufs, sie steigt also von selbst. Lädst du ein Bundle von einem erneut gestarteten Lauf hoch, hat es denselben Versionscode wie das erste.

In die Play Console lädst du die Datei selbst hoch. Das Repo ist öffentlich, deshalb kann jeder mit einem GitHub-Konto das Bundle herunterladen. Es enthält nur, was auch in der App steckt, und keinen Schlüssel.

Ändert ein Pull Request die App oder den Workflow, baut dieser das Bundle zur Probe mit einem Wegwerf-Schlüssel und lädt nichts hoch. Eine Änderung nur an `Client.UI` löst das nicht aus.

### Upload-Schlüssel

Der Workflow signiert mit dem Upload-Schlüssel. Den Schlüssel, mit dem die App beim Nutzer ankommt, verwaltet Google (Play App Signing). Geht der Upload-Schlüssel verloren, lässt er sich deshalb in der Play Console ersetzen.

Du legst ihn einmal auf deinem Rechner an, `keytool` gehört zum JDK. Der Alias muss `upload` heißen, und das Passwort gilt für Datei und Schlüssel:

```
keytool -genkeypair -keystore edvaniq-upload.keystore -storetype PKCS12 -alias upload -keyalg RSA -keysize 4096 -validity 10000
```

Danach kommen zwei Secrets in das Environment `production`:

| Secret | Inhalt |
|---|---|
| `ANDROID_KEYSTORE` | die Datei `edvaniq-upload.keystore` als Base64 |
| `ANDROID_KEYSTORE_PASSWORD` | ihr Passwort |

Die Datei und ihr Passwort gehören in den Passwortmanager und nie ins Repo. Fehlt eines der Secrets, ist der Lauf rot und nennt den Grund. Den Deploy betrifft das nicht.

## Aussehen unter Android

Seit Android 15 zeichnet eine App, die für API 35 oder höher gebaut ist, immer bis an den Bildschirmrand, und MAUI lässt seit .NET 10 auch die Seite dorthin reichen. `MainPage.xaml` hält deshalb mit `SafeAreaEdges="Container"` Platz für Statusleiste und Navigationsleiste frei. Dahinter liegt die Papierfarbe der Shell. Die App läuft immer im dunklen Design (`UserAppTheme` in `App.xaml`), damit Uhrzeit und Akkustand darauf hell und lesbar sind, egal was am Gerät eingestellt ist.

Das Icon besteht aus zwei Dateien: `appicon.svg` ist der Hintergrund mit der Farbfläche, `appiconfg.svg` der Faden mit dem Punkt. Android schneidet das Icon je nach Gerät rund oder eckig zu, deshalb füllt das Motiv nur die mittleren zwei Drittel. Für das einfarbige Themen-Icon nimmt Android nur den Vordergrund. Das Startbild (`splash.svg`) zeigt dasselbe Motiv.

## Grenzen

Die App spricht immer mit dem öffentlichen Web-Host `https://edvaniq.nullradix.de`, die Adresse steht fest in `MauiProgram.cs`. Die Seiten stammen aus dem lokalen Build, alle Daten aber vom Stand auf dem Server. Ein lokal gestartetes Backend erreicht die App nicht, denn `localhost` ist auf dem Gerät das Gerät selbst.

Der Workflow „CI“ baut die App nicht, weil sein Runner keine MAUI-Workload hat und er das Projekt vor dem Build aus der Solution nimmt. Ob die App noch baut, zeigt also erst der Workflow „Android bundle“ oder ein lokaler Build. Eine einstellbare Backend-Adresse und Login kommen erst mit der Android-Test-APK nach dem MVP-Kern.
