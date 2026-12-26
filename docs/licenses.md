# Lizenzen

Edvaniq nutzt nur Drittkomponenten mit geprüfter freier Lizenz. Drittkomponente ist alles, was nicht in diesem Repo entsteht: NuGet-Pakete, .NET-Tools, übernommener Code, Container-Images, Schriften, GitHub Actions und Programme in der CI, später auch Icons, KI-Modelle und Demo-Material. Hier stehen die Prüfregel, die Liste aller Komponenten und der Weg, auf dem eine neue dazukommt.

Die Web-Shell zeigt die Liste unter `/open-source` mit Komponente und Lizenz, ohne Login. Diese Datei ist dafür in `Edvaniq.Client.UI` eingebettet, die Seite zeigt also immer den Stand des Commits, aus dem gebaut wurde. Wer Überschriften oder Spalten der Liste umbenennt, ändert damit auch die Seite.

## Prüfregel

Lizenzen werden mit ihrer [SPDX-Kennung](https://spdx.org/licenses/) angegeben.

**Erlaubt** sind `MIT`, `Apache-2.0`, `BSD-2-Clause`, `BSD-3-Clause`, `ISC`, `Zlib` und `0BSD`, für Schriften zusätzlich `OFL-1.1`.

Ein Ausdruck mit `AND` ist erlaubt, wenn jeder Teil erlaubt ist, einer mit `OR`, wenn mindestens ein Teil erlaubt ist.

**Ausgeschlossen** sind:

- `GPL`, `AGPL` und `SSPL` für Code, der in einem Edvaniq-Prozess läuft oder in einem Edvaniq-Image steckt.
- Lizenzen, die Geld kosten oder die Nutzung begrenzen: kommerzielle Lizenzen, Grenzen bei Umsatz oder Nutzerzahl und „source available“ wie `BUSL-1.1`, `Elastic-2.0` oder Commons Clause. Beispiele sind MassTransit ab v9 und iText.
- Komponenten ohne erkennbare Lizenz.

**Nur mit Einzelfreigabe** kommt eine Komponente dazu, deren Lizenz weder erlaubt noch ausgeschlossen ist, etwa `LGPL`, `MPL-2.0` oder die Lizenzbedingungen des Herstellers einer Zielplattform. Sie steht dann mit Begründung in der Liste, ihr Einsatz beginnt mit „Einzelfreigabe:“.

**Server-Software**, die als eigener Prozess unverändert läuft und nicht in ein Edvaniq-Image gebaut wird, darf unter `GPL` stehen, etwa MySQL. Sie steht trotzdem in der Liste, ihr Einsatz beginnt mit „Server-Software:“.

**KI-Modelle** nutzt Edvaniq nur als Dienst über eine API. Kein Modell steckt in einem Edvaniq-Image oder wird ausgeliefert, deshalb stehen sie nicht in der Liste. Ob ein Modell und sein Anbieter genutzt werden dürfen, entscheidet die Wahl des Anbieters nach dessen veröffentlichten Bedingungen. Läuft einmal ein Modell selbst in einem Prozess oder Image, kommt es wie jede andere Komponente mit seiner Lizenz in die Liste.

**Erlaubt für Inhalte**, also Texte, Bilder und Demo-Material, sind `CC0-1.0`, `CC-BY-4.0` und `CC-BY-SA-4.0`. Bei den beiden letzten gehört zu jedem Einsatz die Namensnennung mit Titel, Urheber, Quelle, Lizenz und dem Hinweis auf Änderungen, bei `CC-BY-SA-4.0` stehen auch Fragen und Zusammenfassungen, die aus dem Inhalt entstehen und die wir zeigen, unter derselben Lizenz. Diese Lizenzen gelten nur für die Tabelle „Inhalte“, nicht für Code.

Indirekte NuGet-Pakete, also Abhängigkeiten der gelisteten Pakete, stehen nicht einzeln in der Liste, solange ihre Lizenz erlaubt ist und als SPDX-Kennung im Paket steht. Alle anderen stehen mit Namen da.

## Liste

### NuGet-Pakete

| Komponente | Lizenz | Einsatz |
|---|---|---|
| `Aspire.AppHost.Sdk` | MIT | SDK des AppHost |
| `Aspire.Hosting.MySql` | MIT | MySQL und phpMyAdmin im AppHost |
| `Aspire.Hosting.Nats` | MIT | NATS im AppHost |
| `Aspire.Hosting.Testing` | MIT | Architekturtests |
| `bunit` | MIT | Komponententests der Clients |
| `Deque.AxeCore.Playwright` | MIT | axe-core in den Barrierefreiheits-Tests der Web-Shell, nur Tests |
| `Markdig` | BSD-2-Clause | Liest Markdown von Nutzern und KI in der UI-Bibliothek, ohne HTML, und hochgeladene Markdown-Dateien im Content-Worker |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | MIT | Token-Prüfung der Services |
| `Microsoft.AspNetCore.Components.Authorization` | MIT | Geschützte Seiten der UI-Bibliothek |
| `Microsoft.AspNetCore.Components.Web` | MIT | UI-Bibliothek |
| `Microsoft.AspNetCore.Components.WebAssembly` | MIT | Web-Client |
| `Microsoft.AspNetCore.Components.WebAssembly.Server` | MIT | Web-Host |
| `Microsoft.AspNetCore.Components.WebView.Maui` | MIT | MAUI-App |
| `Microsoft.AspNetCore.Mvc.Testing` | MIT | Integrationstests |
| `Microsoft.Bcl.Cryptography` | MIT | über die Token-Prüfung. Fest auf eine Version ab 10.0.16 gesetzt wegen GHSA-jhxf-6qff-p2jg. |
| `Microsoft.EntityFrameworkCore` | MIT | EF Core, Version zentral festgelegt |
| `Microsoft.EntityFrameworkCore.Design` | MIT | Migrationen |
| `Microsoft.EntityFrameworkCore.Relational` | MIT | EF Core, Version zentral festgelegt |
| `Microsoft.Extensions.AI.Abstractions` | MIT | KI-Zugang (`IChatClient`), simulierter und echter Anbieter |
| `Microsoft.Extensions.Diagnostics.HealthChecks` | MIT | DB-Prüfung für Health |
| `Microsoft.Extensions.Hosting` | MIT | Worker |
| `Microsoft.Extensions.Http` | MIT | Eigenes Token eines Service für interne Abfragen in `BuildingBlocks.Infrastructure` |
| `Microsoft.Extensions.Http.Resilience` | MIT | ServiceDefaults, KI-Zugang (ohne Wiederholungen), Tests |
| `Microsoft.Extensions.Logging.Abstractions` | MIT | Logzeilen in der Application-Schicht eines Service |
| `Microsoft.Extensions.Logging.Debug` | MIT | MAUI-App |
| `Microsoft.Extensions.ServiceDiscovery` | MIT | ServiceDefaults |
| `Microsoft.Extensions.ServiceDiscovery.Yarp` | MIT | Gateway, Web-Host |
| `Microsoft.Extensions.Validation` | MIT | über die Formulare der UI-Bibliothek. Fest auf eine Version ab 10.0.16 gesetzt wegen GHSA-rqwp-67g9-2w53. |
| `Microsoft.IdentityModel.JsonWebTokens` | MIT | Tokens in Tests |
| `Microsoft.Maui.Controls` | MIT | MAUI-App |
| `Microsoft.Playwright` | MIT | Steuert den Browser der Barrierefreiheits-Tests, nur Tests. Bringt Playwright (Apache-2.0) und Node.js (MIT) mit. |
| `MySql.Data` | GPL-2.0-only WITH Universal-FOSS-exception-1.0 | Vorläufige Ausnahme: DB-Verbindung der Services, siehe [Vorläufige Ausnahmen](#vorläufige-ausnahmen) |
| `MySql.EntityFrameworkCore` | GPL-2.0-only WITH Universal-FOSS-exception-1.0 | Vorläufige Ausnahme: EF-Provider der Services, siehe [Vorläufige Ausnahmen](#vorläufige-ausnahmen) |
| `MySqlConnector` | MIT | über den Health-Check von `Aspire.Hosting.MySql`, nur im AppHost. Fest auf eine Version ab 2.6.1 gesetzt wegen GHSA-473q-m89c-ghf8. |
| `NATS.Net` | Apache-2.0 | Anbindung des Brokers in `BuildingBlocks.Messaging` |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | Apache-2.0 | ServiceDefaults |
| `OpenTelemetry.Extensions.Hosting` | Apache-2.0 | ServiceDefaults |
| `OpenTelemetry.Instrumentation.AspNetCore` | Apache-2.0 | ServiceDefaults |
| `OpenTelemetry.Instrumentation.Http` | Apache-2.0 | ServiceDefaults |
| `OpenTelemetry.Instrumentation.Runtime` | Apache-2.0 | ServiceDefaults |
| `PdfPig` | Apache-2.0 | Liest den Text hochgeladener PDFs im Content-Worker, Seite für Seite in Lesereihenfolge |
| `Testcontainers.MySql` | MIT | Integrationstests |
| `Testcontainers.Nats` | MIT | NATS in den Integrationstests |
| `xunit.v3.extensibility.core` | Apache-2.0 | Tests |
| `xunit.v3.mtp-v2` | Apache-2.0 | Tests |
| `YamlDotNet` | MIT | über Aspire, nur im AppHost und in Tests. Fest auf eine Version ab 18.1.2 gesetzt wegen GHSA-r5w3-c3gf-w53h. |
| `Yarp.ReverseProxy` | MIT | Gateway, Web-Host |

### Indirekte NuGet-Pakete

Diese Pakete kommen über ein gelistetes Paket dazu und haben keine erlaubte SPDX-Kennung im Paket. Ihre Lizenz ist von Hand geprüft.

| Komponente | Lizenz | Einsatz |
|---|---|---|
| `Deque.AxeCore.Commons` | MPL-2.0 | Einzelfreigabe: über `Deque.AxeCore.Playwright`, enthält axe-core. Nur in den Barrierefreiheits-Tests, unverändert und in keinem Prozess und keinem Image. Entschieden am 21.10.2026. |
| `Fractions` | BSD-2-Clause | über Aspire, nur AppHost und Tests. Die Lizenz liegt nur als Datei im Paket. |
| `K4os.Compression.LZ4` | MIT | über `MySql.Data`. Die Lizenz steht nur als Link im Paket. |
| `K4os.Compression.LZ4.Streams` | MIT | über `MySql.Data`. Die Lizenz steht nur als Link im Paket. |
| `K4os.Hash.xxHash` | MIT | über `MySql.Data`. Die Lizenz steht nur als Link im Paket. |
| `Microsoft.Graphics.Win2D` | Lizenzbedingungen von Microsoft | Einzelfreigabe: über MAUI, nur die App unter Windows. Kostenlos, Bestandteil der Zielplattform. |
| `Microsoft.Web.WebView2` | Lizenzbedingungen von Microsoft | Einzelfreigabe: über MAUI, nur die App unter Windows. Kostenlos, Bestandteil der Zielplattform. |
| `Microsoft.Windows.SDK.BuildTools` | Lizenzbedingungen von Microsoft | Einzelfreigabe: über MAUI, nur der Build der App unter Windows. Kostenlos, Bestandteil der Zielplattform. |
| `Microsoft.WindowsAppSDK` | Lizenzbedingungen von Microsoft | Einzelfreigabe: über MAUI, nur die App unter Windows. Kostenlos, Bestandteil der Zielplattform. |

### Tools und Programme

| Komponente | Lizenz | Einsatz |
|---|---|---|
| .NET SDK und Runtime | MIT | Build und Laufzeit aller Prozesse |
| `aspire.cli` | MIT | Start des AppHost mit `dotnet run` |
| Chromium (Headless Shell von Playwright) | BSD-3-Clause | Browser der Barrierefreiheits-Tests, lokal und in der CI. Kommt mit `playwright.ps1 install`, wird nicht ausgeliefert. Die Komponenten darin stehen unter ihren eigenen Lizenzen. |
| `dotnet-ef` | MIT | Migrationen anlegen (`dotnet-tools.json`) |
| ffmpeg (von Playwright) | LGPL-2.1-or-later | Einzelfreigabe: kommt mit Chromium, Playwright nutzt es nur für Videoaufnahmen, die Edvaniq nicht macht. Eigener Prozess, unverändert, nicht ausgeliefert. |
| gitleaks | MIT | Secret-Scan in der CI |

### Übernommener Code

| Komponente | Lizenz | Einsatz |
|---|---|---|
| `py-fsrs` | MIT | Verfahren FSRS-6 für Karteikarten, nach C# portiert (`Fsrs` in `Edvaniq.Services.Flashcards.Domain`, Lizenztext daneben) |

### Schriften

| Komponente | Lizenz | Einsatz |
|---|---|---|
| Hanken Grotesk | OFL-1.1 | Fließtext und Bedienelemente in Web und App, unverändert von Google Fonts, Lizenztext daneben (`fonts` in `Edvaniq.Client.DesignSystem`) |
| Newsreader | OFL-1.1 | Überschriften in Web und App, unverändert von Google Fonts, Lizenztext daneben (`fonts` in `Edvaniq.Client.DesignSystem`) |
| STIX Two Math | OFL-1.1 | Formeln in Web und App, unverändert von Google Fonts, lädt erst mit einer Formel, Lizenztext daneben (`fonts` in `Edvaniq.Client.DesignSystem`) |

### GitHub Actions

| Komponente | Lizenz | Einsatz |
|---|---|---|
| `actions/cache` | MIT | CI |
| `actions/checkout` | MIT | CI und Deploy |
| `actions/setup-dotnet` | MIT | CI |
| `actions/upload-artifact` | MIT | Android-Bundle |

### Container-Images

| Komponente | Lizenz | Einsatz |
|---|---|---|
| Grype (`anchore/grype`) | Apache-2.0 | Schwachstellen-Scan der Images in der CI |
| `mcr.microsoft.com/dotnet/aspnet` | MIT | Basis der Edvaniq-Images mit ASP.NET Core. Die Pakete des Betriebssystems darin stehen unter ihren eigenen Lizenzen. |
| `mcr.microsoft.com/dotnet/runtime` | MIT | Basis der Images der Worker. Die Pakete des Betriebssystems darin stehen unter ihren eigenen Lizenzen. |
| `mysql` | GPL-2.0-only | Server-Software: Datenbank auf dem Server, lokal und in Integrationstests, läuft unverändert als eigener Prozess. |
| `nats` | Apache-2.0 | Server-Software: Broker auf dem Server, lokal und in Integrationstests, läuft unverändert als eigener Prozess. Variante `-alpine`, weil der Health-Check auf dem Server `wget` braucht. Die Pakete von Alpine darin stehen unter ihren eigenen Lizenzen. |
| `phpmyadmin` | GPL-2.0-only | Server-Software: nur lokal über Aspire, läuft unverändert als eigener Prozess. |

### Inhalte

| Komponente | Lizenz | Einsatz |
|---|---|---|
| Demo-Material „Algorithmen: Suchen, Sortieren, Komplexität“ | CC0-1.0 | Material des Demo-Lernziels (`Demo/*.md` in `Edvaniq.Services.Content.Application`), vom Edvaniq-Team für Edvaniq geschrieben. Gemeinfrei gewidmet, eine Namensnennung ist nicht nötig. |

## Vorläufige Ausnahmen

`MySql.Data` und `MySql.EntityFrameworkCore` stehen unter `GPL-2.0-only WITH Universal-FOSS-exception-1.0` und stecken in jedem Service mit Datenbank, also auch in dessen Image. Nach der Prüfregel wäre das ausgeschlossen. Sie sind trotzdem vorläufig freigegeben, weil `MySql.EntityFrameworkCore` der festgelegte EF-Provider ist: Die freie Alternative Pomelo unterstützt nur EF Core 9. Ob die Ausnahme der Lizenz für Edvaniq reicht, ist noch nicht geklärt. Bis dahin kommt keine weitere Komponente unter `GPL` dazu.

## Neue Komponente aufnehmen

1. Vor dem ersten Einsatz die Lizenz feststellen. Bei NuGet steht sie als SPDX-Ausdruck in der nuspec, sonst in der LICENSE-Datei des Projekts. Steht dort nur ein Link oder eine Datei, liest du den Text und bestimmst die passende SPDX-Kennung.
2. Mit der Prüfregel vergleichen. Ist die Lizenz ausgeschlossen, nimm eine Alternative. Ist sie unklar, kommt die Komponente nicht ins Repo, bis ein Issue mit Label `legal` sie entschieden hat.
3. Im selben Pull Request eine Zeile in die passende Tabelle eintragen, bei einer Einzelfreigabe mit Begründung. Ein indirektes Paket kommt nur dazu, wenn seine Lizenz nicht erlaubt ist oder nicht als SPDX-Kennung im Paket steht.
4. Die CI prüft die Liste (siehe unten), der Reviewer die Begründung und alles, was die CI nicht sieht.
5. Bei einem Update auf eine neue Hauptversion nachsehen, ob sich die Lizenz geändert hat. MassTransit zum Beispiel ist mit v9 kommerziell geworden.
6. Fällt eine Komponente weg, kommt ihre Zeile mit raus.

## Wie geprüft wird

`LicenseTests` in `Edvaniq.ArchitectureTests` gleicht diese Datei bei jedem Pull Request im Pflicht-Schritt „Architecture tests“ mit dem Repo ab. Jede Abweichung steht als eigene Zeile in der Meldung, und schon eine macht die CI rot:

- ein direktes Paket aus `Directory.Packages.props`, ein SDK unter `msbuild-sdks` in `global.json` oder ein SDK mit Version in einer Projektdatei ohne Zeile unter „NuGet-Pakete“, oder eine Zeile dort ohne solches Paket
- ein Paket aus `obj/project.assets.json` eines Projekts in `Edvaniq.slnx`, dessen nuspec eine andere Lizenz nennt als die Liste
- ein indirektes Paket ohne Zeile, dessen Lizenz nicht erlaubt ist oder nur als Datei oder Link im Paket steht
- eine Zeile mit nicht erlaubter Lizenz, deren Einsatz nicht mit „Einzelfreigabe:“, „Vorläufige Ausnahme:“ oder „Server-Software:“ beginnt, unter „Inhalte“ eine Lizenz außerhalb von „Erlaubt für Inhalte“
- ein Tool aus `dotnet-tools.json`, eine Action aus `.github/workflows` oder ein Image aus `deploy`, den Workflows oder `tests` ohne Zeile

Nicht sehen kann der Test die Basis-Images des SDK, die Images, die Aspire selbst holt, und Programme, die ein Workflow herunterlädt, wie gitleaks und Chromium. Auch „Übernommener Code“ gleicht er nicht mit dem Repo ab. Das alles prüft der Reviewer. Der Test liest die Überschriften, Spalten und die Absätze „Erlaubt“ und „Erlaubt für Inhalte“ dieser Datei. Benenne sie nicht um, ohne den Test anzupassen.

Selbst nachsehen kannst du nach einem Restore so:

```
dotnet test --project tests/Edvaniq.ArchitectureTests --filter-class "*LicenseTests"
```
