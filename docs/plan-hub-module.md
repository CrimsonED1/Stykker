# Plan: Alle Stykker-Werkzeuge als Module im Hub

Stand 2026-11-21 · umgesetzt (M1–M7, Stand unten) · gehört zu [plan-stykkernode.md](plan-stykkernode.md) (Kopplung, Zentrale,
Knoten) · Mockup: [design/mockup-hub-module.html](design/mockup-hub-module.html)

## 1. Wunsch

Aus deinen Nachrichten vom 2026-11-21, in Prüfbares übersetzt:

1. Der Hub bindet **alle Stykker-Werkzeuge per Code** ein.
2. Sie laufen **im Hub-Prozess, immer und automatisch**, ohne eigene Exes. Ein Zustand „läuft / läuft nicht“ ist
   überflüssig.
3. Jedes Werkzeug behält **seine Einstellungen**, erreichbar in der Zentrale.
4. **Weitere Server-Tools** lassen sich **optional** einbinden (eigene wie StykkerHome, fremde wie Qwen Code).
5. Eine Oberfläche im Browser, am PC wie am Handy.
6. Der Monitor ist der Hub selbst und hat keine eigene Kachel; SYS zeigt Gesamtwerte und Prozesse.
7. Der **Starter ist kein Modul**, sondern kommt als **Dienst** in die Zentrale (3.5).

**Das ist ein Kurswechsel** gegenüber Entscheidung A im Knoten-Plan (dort: eigene Prozesse mit Weiterleitung). Jetzt
gilt die Alternative aus Abschnitt 4.4 dort: **alle Module in einem Prozess.** Der Knoten (StykkerNode) als eigenes
Programm entfällt; der Hub ist Knoten und Zentrale zugleich.

## 2. Ist-Stand

Aus dem Code geprüft am 2026-11-21.

| Werkzeug | Aufbau heute | Eigener Port | Was für den Umbau zählt |
|---|---|---|---|
| Hub (Monitor, Zentrale) | `Core`, `Platform.Windows`, `Server` (ASP.NET), `UI` (Photino) | 17400 | wird der Host |
| StykkerSYS | `Core`, `Platform.Windows`, `Server` (ASP.NET), `UI` | 17402 | Web-Teil aus `Server` herauslösen |
| StykkerMeshShare | `Core`, `Server` (ASP.NET), `UI` | 17404 (Web **und** Abgleich zwischen PCs, UDP-Suche) | der Abgleich braucht den Port weiter |
| StykkerLLM | `Core`, `Platform.Windows`, `Server`, `UI`, `Cli`, `Host` | 17401, Proxy 17500, UDP 17501 | groß (rund 300 Dateien), BUSL-1.1, hängt nicht an `Stykker.Shared` |
| Stykker Starter | `Core`, `Platform.Windows`, `App` (Photino, Seite eingebettet) | – | **bleibt draußen** (3.5) |
| Stykker Display | ein Projekt, Tray | – | klein; Logik wird ein Modul |
| StykkerCMD | Avalonia, Web noch nicht gebaut | 17403 (reserviert) | kommt als Modul, wenn das Web steht |

Gut für den Umbau: Jedes Werkzeug hat seine Logik schon in einem `Core` ohne Oberfläche, und die Server sind
ASP.NET mit .NET 10. Die Kopplung (`Stykker.Pairing`) ist schon gemeinsam.

## 3. Zielbild

### 3.1 Ein Prozess, viele Module

- `StykkerHub-Server.exe` ist der **einzige Prozess**. Er lädt beim Start alle Module, die er kennt, und lässt sie
  laufen, bis er endet. Kein Modul hat eine eigene Exe, kein Modul wird einzeln gestartet.
- Der Hub-Fenster (Photino) und der Autostart starten diesen einen Prozess.
- Ein Modul lässt sich in den Einstellungen **abschalten**; dann lädt der Host es beim nächsten Start nicht. Das ist
  der einzige Schalter, kein Laufzustand.

### 3.2 Was ein Modul ist (per Code)

Neue Schnittstelle in `Stykker.Shared` (`Modules/IStykkerModule.cs`):

```csharp
public interface IStykkerModule
{
    ModuleInfo Info { get; }                                       // Id, Name, eine Zeile, Farbe, Pfad (/sys)
    void AddServices(IServiceCollection services, ModuleContext ctx);  // eigene Dienste, Datenordner, Einstellungen
    void MapEndpoints(IEndpointRouteBuilder routes);               // Seiten und API unter /<id>/…
    IEnumerable<ListenerRequest> ExtraListeners { get; }           // z. B. MeshShare 17404, LLM-Proxy 17500
    ModuleTile Tile();                                             // Kachel für die Zentrale
    Task<ModuleTile> RunAsync(string actionId, CancellationToken ct);  // Aktion aus der Kachel (admin)
    ModuleSettings Settings { get; }                               // Einstellungen: lesen, prüfen, speichern
}
```

- Je Werkzeug ein neues Projekt **`<Tool>.Module`** (Razor-Klassenbibliothek), z. B. `sys/src/StykkerSys.Module`.
  Hinein wandert, was heute in `<Tool>.Server` steht: Endpunkte, Seiten, `wwwroot` (als statische Web-Assets unter
  `/_content/<Tool>.Module/`).
- Die Liste der Module steht **im Code des Hosts** (`hub/src/StykkerHub.Server/Modules.cs`): eine Zeile je Modul.
  Ein neues Werkzeug ist dann ein Projekt mit `IStykkerModule` und eine Zeile dort.
- Jedes Modul bekommt **seinen Pfad**: `/sys/`, `/llm/`, `/mesh/`, `/display/`, `/starter/`. Seiten, API und
  WebSockets liegen darunter. Die Zentrale zeigt das Modul im Frame unter derselben Adresse wie die Zentrale.
- **Ein Origin für alles:** Kopplung, Cookie und Host-Regel gelten einmal, am Host. Die Prüfungen je Port
  (`PairingGate` in SYS, `AccessGate` in LLM) werden eine Prüfung im Host, die die Rolle **je Modul** aus dem Pfad
  nimmt. Das Problem „Weiterleitung von Loopback gilt als lokal“ (Abschnitt 4.6 im Knoten-Plan) entfällt, weil nichts
  mehr weitergeleitet wird.

### 3.3 Einstellungen

- Jedes Modul behält **seine Einstellungsdatei** am bisherigen Ort (z. B. der Datenordner von StykkerLLM, `settings.json`
  von Display). Der Host gibt jedem Modul seinen Datenordner über `ModuleContext`; es wird nichts umgezogen.
- Die Zentrale hat je Modul **Settings**: die Einstellungsseite des Moduls im Frame (`/<id>/settings?embed=1`).
  Jedes Modul baut seine Seite selbst; der Vertrag schreibt nur den Pfad vor.
- Dazu ein gemeinsamer Teil im Host: Modul an/aus, Reihenfolge in der Leiste, eigene Ports (`ExtraListeners`).
  Er steht in `stykker.json` unter `modules`.

### 3.4 Kacheln und Aktionen

- Die Kachel ist kleiner als vorher geplant: **kein Laufzustand**. Ein Zustand erscheint nur, wenn etwas nicht
  stimmt (`warn` oder `bad` mit einem Satz, z. B. „Sync paused“, „No model loaded“).
- Bis zu drei Werte und drei Aktionen. Unten **Open**, **Settings**, **New tab**.
- Die Zentrale ruft `Tile()` direkt im Prozess auf, kein HTTP. Eine Aktion geht an
  `POST /api/hub/modules/{id}/actions/{action}`; der Host prüft Herkunft, Gerät und Rolle `admin` für das Modul und
  ruft `RunAsync`. Ein Modul, das länger als 2 s braucht, bekommt „No answer“ und bremst die anderen nicht.
- Ein Modul, das beim Laden scheitert, zeigt eine Kachel mit `bad` und der Meldung; die anderen laufen weiter (3.7).

### 3.5 Die Werkzeuge im Einzelnen

| Modul | Pfad | Zusätzliche Ports | Kachel | Aktionen |
|---|---|---|---|---|
| SYS | `/sys` | – | CPU, GPU, Speicher; Prozesse, nicht reagierend, größter Verbraucher | – |
| LLM | eigener Port 17401 | Proxy 17500, Suche UDP 17501, Hosts | Modell, tok/s, VRAM | Modell entladen |
| MeshShare | `/meshshare` | 17404 (Abgleich TCP, Suche UDP), 17444 | Abgleich, PCs online | Sync an/aus |
| Display | `/display` | – | welche Monitore an | ein Schalter je Monitor |
| CMD | `/cmd` | – | später | später |

- **Display:** Die Monitore schalten geht nur in der Windows-Sitzung des Benutzers. Der Hub läuft dort (Fenster oder
  Autostart), also passt es. Die App Display behält ihr Tray; im Hub-Tray kommt ein Untermenü „Displays“ dazu.
- **Starter: kein Modul, sondern ein Dienst** (entschieden 2026-11-21). Er bleibt ein eigenes Programm, das fremde
  Programme startet (StykkerHome, MediaMTX) und der Hub selbst. In der Zentrale erscheint er unter „Services“ wie
  StykkerHome (3.6). Dafür liefert er seine vorhandene Seite zusätzlich über einen kleinen Server nur auf
  `127.0.0.1:17405` aus, mit der gemeinsamen Prüfung (`PairingGate`), und spricht den HTTP-Vertrag (`/api/module`):
  Kachel „5 of 6 programs running“, Aktionen „Start all“ und „Update“. Der Eintrag ist in der Zentrale schon
  vorgegeben (Art `frame`), weil der Starter zur Suite gehört; abschaltbar wie jeder Dienst.
- **LLM:** der größte Brocken. Proxy und Model-Hosts müssen weiter auf ihren Ports antworten
  (`ExtraListeners`), installierte StykkerHost-Agenten verbinden sich weiter (Abschnitt 7 im Knoten-Plan).

### 3.6 Weitere Server-Tools (optional)

Außerhalb der Suite bleibt alles, wie es im ersten Entwurf stand: ein Eintrag in `stykker.json` mit
`"external": true` und einer Art.

| Art | Was die Zentrale tut | Beispiel |
|---|---|---|
| `link` | öffnet in einem neuen Tab | Router |
| `frame` | Adresse im Frame, wenn der Dienst es erlaubt | StykkerHome |
| `forward` | Weiterleitung auf eigenem Port mit Token (**gibt es**) | Qwen Code |

Bei Diensten **bleibt** der Zustand (Reachable / No answer), denn sie laufen außerhalb. Spricht ein Dienst den
HTTP-Vertrag (`/api/module` mit `contract: 1`), bekommt er Kachel und Aktionen wie ein Modul.

### 3.7 Ein Prozess: was das kostet

- **Ein Absturz trifft alle.** Ausgleich: Jedes Modul läuft hinter einer Fehlergrenze (Ausnahmen beim Laden, in
  Hintergrunddiensten und in `Tile()` werden gefangen und als Kachel `bad` gezeigt). Ein echter Prozessabsturz
  (Stack Overflow, native Fehler) bleibt ein Risiko; der Autostart startet der Hub neu.
- **Ein Modul neu laden geht nur mit dem ganzen Hub.** Einstellungen, die ohne Neustart wirken sollen, muss das Modul
  selbst neu lesen.
- **Ein Update betrifft alles:** neue Version = Hub neu starten.
- **Lizenzen:** seit L0 (unten) alle Werkzeuge BUSL-1.1; `shared/` bleibt Apache-2.0.

## 4. Schritte

| # | Inhalt | Fertig, wenn |
|---|---|---|
| **M1** | `IStykkerModule`, `ModuleContext`, Host-Liste, gemeinsame Prüfung je Pfad im Hub. Display als erstes Modul (klein, keine Abhängigkeiten). | TV aus der Zentrale schaltbar; Display-Einstellungen im Frame; Viewer 403. |
| **M2** | SYS als Modul (`StykkerSys.Module`). | SYS unter `/sys` mit allen Funktionen; Tests von SYS grün; Rolle je Modul geprüft. |
| **M3** | Neue Zentrale: Kacheln ohne Laufzustand, Settings, Aktionen, Modul an/aus. | Browserprüfung 375 und 1440 px; ein Modul, das beim Laden scheitert, zeigt `bad`, die anderen laufen. |
| **M4** | MeshShare als Modul, Abgleich auf 17404 im Hub-Prozess. | Abgleich mit einem zweiten PC läuft wie vorher. |
| **M5** | LLM als Modul, Proxy und Hosts auf ihren Ports. Eigene Planung vorher (Umfang). | Alle LLM-Tests grün; Claude Code über 17500; ein StykkerHost verbindet sich. |
| **M6** | Dienste `link` und `frame`, Dialog „Add a service“, StykkerHome als erster `frame`. | StykkerHome im Frame; Qwen (`forward`) unverändert. |
| **M7** | Starter als Dienst: Server auf `127.0.0.1:17405`, `/api/module`, vorgegebener Eintrag in der Zentrale. | Starter-Seite im Frame; „Start all“ aus der Kachel als Admin, Viewer 403; ohne laufenden Starter „No answer“. |

M1 bringt sofort den TV-Schalter in die Zentrale und prüft den Modul-Weg an einem kleinen Werkzeug.

## 5. Entscheidungen

| # | Frage | Empfehlung | Warum |
|---|---|---|---|
| **A** | Die eigenständigen Exes (`StykkerSYS-Server.exe`, `StykkerUI.exe`, Display-Tray …): weg oder als dünne Hülle um dasselbe Modul behalten? | **Behalten als Hülle**, aber nicht mehr ausliefern, solange niemand sie braucht | AGENTS-Regel „jede App läuft allein“; die Hülle kostet fast nichts, weil sie nur das Modul lädt. |
| **B** | LLM auch in den Hub, oder bleibt LLM wegen Proxy und Größe ein eigener Prozess, der nur als Dienst eingebunden ist? | **Auch in den Hub, aber als letztes Modul (M5)** | Dein Wunsch „alle“. Erst lernen wir mit den kleinen Modulen. |
| **C** | Wo steht die Liste der Module? | Im Code des Hosts, an/aus in `stykker.json` | „Per Code“; abschalten ohne Neubau. |
| **D** | Trays | Entschieden: jede App behält ihr Tray; der Hub hat eins für sich (unten) | – |

Von dir entschieden am 2026-11-21:

- **B: ja.** LLM kommt in den Hub, als letztes Modul (M5).
- **C: ja.** Die Liste der Module steht im Code des Hosts; an/aus in `stykker.json`.
- **A und D (präzisiert):** Alle Werkzeuge und der Starter **bleiben als eigene Programme bestehen, mit ihren
  Trays**, unverändert nutzbar. Der Hub verbindet sie nur: `StykkerHub-Server.exe` lädt die Module direkt per Code,
  ohne die anderen Exes zu starten. Der Hub besteht aus zwei Exes: `StykkerHub.exe` (Fenster, einziges Tray des Hub)
  und `StykkerHub-Server.exe`. Das Fenster beendet den Server, wenn es endet.
- **Doppelt laufen:** Läuft eine App schon allein, wenn der Hub ihr Modul lädt, **beendet der Hub die App** (erst
  höflich schließen, nach 10 s beenden; nur Prozesse mit dem Programmnamen aus dem Katalog) und zeigt eine Meldung
  („StykkerLLM was running on its own and was closed; it runs in the hub now“). Danach lädt es das Modul.
- **Beenden:** Endet der Hub, endet alles, was kein Dienst ist (alle Module). Je Dienst gibt es die Einstellung
  **„Stop when the hub closes“** (Vorgabe aus). Sie wirkt nur auf Dienste auf diesem PC, deren Programm bekannt ist:
  beim Starter über sein Programm, bei anderen über ein Feld `program` im Eintrag. Beendet wird höflich, nach 10 s
  hart, nur Prozesse genau dieses Programms.
- **Einstellungen:** App allein und Modul im Hub nutzen **dieselben Einstellungen und denselben Datenordner**
  (Pflicht). Da nie beide gleichzeitig laufen, gibt es keinen Konflikt.

### Nach der Prüfung (2026-11-21)

Eine Prüfung des Plans am Code fand Lücken. Ergänzt:

- **LLM behält 17401** (und den Übergang 8078) als zusätzlichen Port im Hub: StykkerHost-Agenten verbinden sich auf
  `ws://<PC>:17401/hosts/connect`, QR-Codes und Adressen nennen 17401 (`llm/src/StykkerLlm.Core/Host/HostLink.cs`,
  `NetInfo.cs`). Unter 17401 antwortet dasselbe Modul wie unter `/llm/`.
- **MeshShare behält 17404** für Web und Abgleich (ältere PCs), 17444 ist der HTTPS-Port über `tailscale serve`.
- **Pfade:** Jedes Modul läuft unter seinem Präfix (`PathBase`), seine Seiten rufen ihre API **relativ** auf. Heute
  sind sie absolut (`/api/snapshot` gibt es in SYS und Hub). Jedes Modul braucht dafür eine Browserprüfung.
- **Netz je Modul:** `--port`, „nur lokal“, `--hub-port` gelten im Hub einmal für 17400; die Zusatzports eines Moduls
  folgen demselben Netzschalter.
- **Datenordner:** Was heute relativ zur Exe aufgelöst wird, bekommt einen festen Ordner über `ModuleContext`. Je
  Modul prüfen, bevor es umzieht.
- **Display:** Die Logik wird erst aus dem einen Projekt gelöst (`StykkerDisplay.Core`). Schalten geht nur in der
  Sitzung des Benutzers; der Hub läuft nie als Windows-Dienst, solange Display ein Modul ist.

Von dir entschieden:

1. **App startet, während der Hub ihr Modul hat:** Das Modul im Hub hält denselben Single-Instance-Mutex wie die App.
   Die App erkennt ihn, startet nicht, öffnet die Zentrale auf ihrer Seite und zeigt einen Hinweis.
2. **Hub beendet eine laufende App:** über das vorhandene Single-Instance-Signal (höflich), nach 10 s hart; Server- und
   Fenster-Exe der App.
3. **LLM nutzt die gemeinsamen Bausteine** (`Stykker.Shared`: Prüfung, Host-Regel, Frame-Regel) statt eigener, im
   Schritt M5.
4. **Lizenz: alles BUSL-1.1.** Alle Werkzeuge und `shared/` wechseln auf BUSL-1.1, wie StykkerLLM. Eigener Schritt
   vor M5 (L0, unten); die Bedingungen (Change Date, Additional Use Grant) übernimmt er von StykkerLLM. Nachtrag 2026-11-21: `shared/`
   bleibt doch Apache-2.0 (L0 unten).
5. **Starter und Hub:** Der Starter startet der Hub und startet es nach einem Absturz neu. Ohne Hub läuft er allein
   weiter, mit seinem Server auf 17405. „Stop when the hub closes“ gibt es beim Starter nicht.

Neuer Schritt: **L0** – Lizenzwechsel aller Werkzeuge und `shared/` auf BUSL-1.1 (LICENSE-Dateien, README-Tabelle,
Kopf der Projekte). Vor M5.

## Stand der Umsetzung

### M1: Modul-Schnittstelle und Display (2026-11-21)

| Wo | Was |
|---|---|
| `shared/src/Stykker.Shared/Modules/IStykkerModule.cs` | Schnittstelle, `ModuleInfo`, `ModuleContext`, Kachel (`ModuleTile`, Werte, Aktionen). |
| `shared/src/Stykker.Shared/Modules/StykkerModules.cs` | Laden, Einhängen unter `/<id>/`, `/api/hub/modules` (Kacheln, höchstens 2 s je Modul), `POST /api/hub/modules/{id}/actions/{action}` (eigene Herkunft und Admin des Moduls), Fehlergrenze je Modul, Pfad → Modul. |
| `shared/src/Stykker.Shared/Web/PairingGate.cs` | `ModuleForPath`: die Rolle wird für das Modul des Pfades gelesen. |
| `display/src/StykkerDisplay.Core` | Die Logik aus der App; dazu `Instance` (Mutex, Beenden-Signal, Marke „in der Zentrale“) und `Watcher` (gemerkten Zustand ohne Fenster halten, alle 3 s). |
| `display/src/StykkerDisplay.Module` | Seite `/display/` (relative Adressen), Kachel mit einem Schalter je Monitor, API zum Schalten (Admin). |
| `display/src/StykkerDisplay` | Die App: hört auf das Beenden-Signal; startet nicht, wenn die Zentrale Display hat, und öffnet die Zentrale. |
| `hub/src/StykkerHub.Server` | Liste der Module (eine Zeile), Start und Ende mit der Zentrale, Module in `/api/hub` und in der Geräteliste, `--no-modules`. `hub.js`/`hub.css`: Kacheln der Module. |

Geprüft (2026-11-21):

- **Build:** Shared, Display und Hub (Release) ohne Warnungen.
- **Tests:** `Stykker.Shared.Tests` 355 von 355 (neu: `StykkerModulesTests`, Pfad → Modul, Kachel zu spät und mit Fehler, Modul scheitert beim Laden, ungültige Ids).
- **Probelauf** (Hub auf 18093, Kopplung und `stykker.json` im Temp-Ordner, Browser auf 127.0.0.1): Kachel zeigt die
  Monitore; TV über die Kachel an („All displays on“) und wieder aus („SAMSUNG off“); Seite `/display/` im Frame mit
  Anordnung und Schaltern; `/display` leitet auf `/display/`; unbekannter Monitor 404; unbekannte Aktion 409. Die App
  lief vorher und hat sich auf das Signal hin beendet, die Kachel nennt es; Mutex und Marke sind gesetzt und nach dem
  Ende frei. 375 px ohne Überlauf.

Nicht geprüft:

- **Viewer und Gerät im Netz:** alle Anfragen kamen von 127.0.0.1 (immer Admin). Die Rolle je Pfad ist nur über den
  Unit-Test von `ModuleOfPath` abgedeckt; ein HTTP-Test mit einem Gerät fehlt (wie `check-pairing`).
- **App starten, während die Zentrale Display hat:** die Meldung ist ein Fenster und wurde nicht ausgelöst; geprüft ist
  nur, dass Mutex und Marke da sind.
- **Harter Abbruch nach 10 s:** nicht ausgelöst (die App beendete sich sofort).
- **Die Monitor-Kachel** steht noch (die neue Übersicht ohne Laufzustand ist M3); **Settings** je Modul und das
  Untermenü „Displays“ im Hub-Tray fehlen noch.

### M2: SYS als Modul, M3: Übersicht (2026-11-21)

| Wo | Was |
|---|---|
| `sys/src/StykkerSys.Web` (neu) | Seiten (`Components`, statisch über `HtmlRenderer`, ohne Router), Skripte und Stil (eingebettet), API und Aktionen (`SysWeb`), das Modul (`SysModule`). Alle Adressen der Seiten relativ. |
| `sys/src/StykkerSys.Server` | Dünne Hülle: `SysWeb.AddServices` und `SysWeb.Map` unter `/`. Startet nicht, wenn die Zentrale SYS hat (Marke), und öffnet die Zentrale. |
| `sys/src/StykkerSys.UI` | Hat die Zentrale SYS, startet das Fenster keinen Server und zeigt die Zentrale auf SYS. |
| `shared/…/Modules/StandaloneApps.cs` | Eigenständige App ablösen (Fenster schließen, nach 10 s beenden; nur genau die Programmnamen) und die Marke `Local\Stykker.InHub.<id>`. |
| `hub/…/Program.cs` | SYS-Modul in der Liste; statische Dateien mit `Cache-Control: no-cache` (sonst blieb `hub.js` nach einem Update alt). |
| `hub/…/hub.js`, `hub.css` | Gruppen „Stykker tools“ und „Services“; keine Monitor-Kachel und kein Monitor in der Leiste (über „Monitor“ in der SYS-Kachel); Balken unter den Werten; „New tab“. |

Geprüft (2026-11-21):

- **Build:** Shared, SYS, Display und Hub (Release) ohne Warnungen.
- **StykkerSYS-Server allein** (Port 18092, Temp-Kopplung): `/`, `/overview`, `/disks`, Skripte, Stil, `/api/snapshot`,
  `/api/overview` mit 200.
- **In der Zentrale** (18093): `/sys` leitet auf `/sys/`; Seiten und API unter `/sys/` mit 200; im Frame lädt die
  Prozessliste (Zahl der Prozesse gesetzt), die Verweise bleiben unter `/sys/`. Kachel SYS mit CPU, GPU, Speicher und
  Prozesszahl. Übersicht: Leiste „Hub, SYS, Display, LLM“, Kacheln SYS, Display, LLM; „Monitor“ öffnet den Monitor.
  375 px ohne Überlauf. Keine Bilder (Regel: keine Bilder von SYS, auch nicht in der Zentrale).

Nicht geprüft: Ablösen eines laufenden StykkerSYS (lief keiner); das Fenster StykkerSYS.exe mit der Zentrale; ein
Gerät im Netz.

### Was als Nächstes kommt

- **M4 MeshShare** und **M5 LLM** sind umgesetzt (eigene Pläne: [plan-meshshare-modul.md](plan-meshshare-modul.md), M5 unten).
- **Settings je Modul:** noch kein Modul hat eine eigene Einstellungsseite; der Knopf fehlt darum.

## 6. Was sich nicht ändert

- Kopplung, Rollen je Modul, Cookie, Host-Regel, Weiterleitung für `forward`.
- Datenordner und Einstellungsdateien der Werkzeuge.
- Port 17400 (Zentrale), 17404 (MeshShare-Abgleich), 17500 und 17501 (LLM).
- Kein neues Paket.

## 7. Risiken

- **Abschnitt 3.7** (ein Prozess).
- **Pfade unter `/sys/` usw.:** Seiten und Skripte, die heute absolute Pfade (`/api/…`) nutzen, brechen. Jedes Modul
  braucht eine Prüfung im Browser.
- **Rollen:** Die Prüfung je Pfad ersetzt drei bestehende Prüfungen. Eigene Tests je Modul und Rolle.
- **LLM-Umfang:** eigener Plan vor M5.

### M5: LLM im Hub (2026-11-21)

Anders als geplant hängt LLM **nicht** unter `/llm/`: LLM ist eine interaktive Blazor-Anwendung (Verbindung über
`/_blazor`) mit eigenem Proxy, Suche und Model-Hosts. Sie unter einem Präfix in die Web-Anwendung der Zentrale zu
falten, hätte Routen, Blazor-Laufzeit und Prüfung vermischt. Stattdessen läuft **derselbe LLM-Server als zweite
Web-Anwendung im Prozess der Zentrale**, auf seinen bisherigen Ports (17401, 8078 im Übergang, Proxy 17500, UDP 17501)
und mit seiner eigenen Prüfung (`AccessGate`, gemeinsame `pairing.dat`). Die Zentrale zeigt ihn im Frame unter seinem
Port, wie vorher.

| Wo | Was |
|---|---|
| `llm/src/StykkerLlm.Web` (neu) | Der bisherige Inhalt von `StykkerLlm.Server` (Seiten, Engine-Host, Prüfung, API) als Razor-Bibliothek; der Programmrumpf ist `LlmServer.RunAsync(args, host, ct)`. Eigene Dateien unter `_content/StykkerLlm.Web/`. |
| `llm/src/StykkerLlm.Server` | Dünne Hülle: `return await LlmServer.RunAsync(args);`, liefert die Blazor-Laufzeit (`RequiresAspNetWebAssets`). |
| `hub/…/LlmModule.cs` | Startet `LlmServer.RunAsync` mit `--no-tray --no-browser --stay`, Inhaltsordner und Manifeste der Zentrale; löst die eigenständige App ab (`StykkerLLM-Server`, `StykkerUI`). Kachel direkt aus dem Zustand der Engine (Modell, Server online, VRAM, GPU, Proxy). `--llm-port`, `--llm-data-dir` für Probeläufe. |
| `shared/…/IStykkerModule.cs` | `ModuleInfo.Port`: ein Modul mit eigener Web-Anwendung wird unter seinem Port gezeigt. |
| `llm/tests` | Vier Tests lesen Quelldateien jetzt aus `src/StykkerLlm.Web`. |

Entscheidung 3 (LLM auf die gemeinsamen Bausteine) ist damit **nicht** umgesetzt: LLM behält auf seinem Port seine
eigene Prüfung, die seit L2 dieselbe Kopplung nutzt. Ein Umbau wäre nur nötig, wenn LLM unter `/llm/` hängen soll.

Geprüft: Build ohne Warnungen (Hub, LLM, MeshShare, SYS, Shared, Display). LLM-Tests 1069 bestanden, 1 übersprungen.
Eigenständiger Server (Temp-Daten, 18402): Seite mit Stil, `blazor.web.js` und `/_blazor` verbunden. Im Hub (18096,
LLM auf 18401, Temp-Daten): Anmeldung, Seite interaktiv, `/api/state` mit allen Teilen, Kachel mit VRAM, GPU, Proxy;
nach dem Ende des Hubs ist 18401 zu.

Nicht geprüft: echte Modellserver im Hub (der Probelauf hatte keinen); Proxy-Anfragen über 17500 im Hub (der echte LLM
belegte 17500 während des Probelaufs); ein StykkerHost; das LLM-Fenster `StykkerUI.exe` neben dem Hub; das Ablösen
einer laufenden App.

### M6: Dienste „link“ und „frame“, M7: Starter als Dienst (2026-11-21)

| Wo | Was |
|---|---|
| `shared/…/Config/HubModules.cs` | Feld `kind` (`link` oder `frame`) für Dienste mit `url`; mit `port` und `target` bleibt es `forward`. Der Monitor steht immer in der Liste, auch wenn `stykker.json` nur Dienste nennt (vorher ersetzte die Datei die ganze Vorgabe). |
| `shared/…/Config/HubConfigWriter.cs` | `AddLink` (nur `http`/`https`, Art `link` oder `frame`); `ServiceListing` mit `Url` und `Kind`; die Ids der Stykker-Werkzeuge sind gesperrt. |
| `hub/…/Program.cs` | `POST /api/hub/services/link`; `/api/hub` nennt die Art; die Liste der Dienste liest `stykker.json` neu, wenn sie sich ändert (ein neuer Link braucht keinen Neustart). |
| `hub/…/hub.js`, `hub.html` | `link` öffnet einen neuen Tab statt des Frames; zweites Formular unter „Services“; Liste mit Art und Adresse. |
| `hub/…/StarterService.cs` | Der Starter unter „Services“: Kachel mit seinen Programmen (aus `starter.json`) und wie viele laufen (Prozesse aus ihrem Kopienordner), „Open Starter“ holt sein Fenster nach vorn (dasselbe Signal wie ein zweiter Start). Die Zentrale beendet ihn nie. |
| `shared/…/IStykkerModule.cs` | `ModuleInfo.Service` und `HasPage`. |

**Abweichung M7:** Der Starter bekommt keinen eigenen Webserver auf 17405 und keine Seite im Frame. Seine Seite spricht
über Photino mit dem Fenster, nicht über HTTP; ein Umbau lohnt erst, wenn der Starter vom Handy aus bedient werden soll.

Geprüft: Build ohne Warnungen; `Stykker.Shared.Tests` 363/363 (neu: `link`/`frame` schreiben und lesen, falsche
Adresse oder Art abgewiesen ohne zu schreiben, Ids der Werkzeuge gesperrt; drei bestehende Tests an den Monitor in der
Liste und die neuen Felder angepasst). Probelauf (18097, Temp-Konfiguration): `link` und `frame` angelegt, `ftp://` und
eine belegte Id abgewiesen; Leiste, Kacheln und Liste zeigen beide; Starter-Kachel „1 of 1 programs running“ mit
„Open Starter“. Nicht geprüft: „Open Starter“ ausgelöst (hätte dein Starter-Fenster nach vorn geholt); ein `frame` mit
einem echten Dienst (StykkerHome).

### L0: Lizenz (2026-11-21)

Alle Werkzeuge stehen unter BUSL-1.1 mit den Bedingungen von StykkerLLM (Lizenzgeber, Nutzung privat und
nicht kommerziell, Wechsel zu Apache-2.0 vier Jahre nach einer Veröffentlichung); je Werkzeug nur „Licensed Work“
angepasst, Kontakt über das Repo `Stykker`. README-Tabellen und Lizenzhinweise der READMEs angepasst. Was vor diesem Tag
unter Apache-2.0 veröffentlicht wurde, bleibt unter Apache-2.0 (eine Lizenz lässt sich nicht rückwirkend ändern).
`shared/` bleibt Apache-2.0 (entschieden am 2026-11-21 nach der Prüfung): die Werkzeuge unter BUSL-1.1 dürfen
Apache-Code nutzen, umgekehrt braucht `shared/` nichts aus den Werkzeugen; so wie für den QR-Encoder am 2026-10-14
schon entschieden.

### Fenster und Tray (2026-11-21)

`StykkerHub.exe` hat das Tray des Hubs (Entscheidung D): X legt das Fenster ins Tray, der Hub läuft weiter; im Tray
„Open StykkerHub“, „Displays ▸“ (je Monitor mit Haken, schaltet über die Aktion des Display-Moduls) und „Shut down“.
Beenden fragt den Server über `POST /api/hub/shutdown` (nur diese Maschine, eigene Herkunft), die Module enden geordnet;
einen selbst gestarteten Server erst hart, wenn sein Prozess nach 45 s noch läuft (nicht der Port zählt: der schließt
zuerst, die Module enden danach). Vorher beendete das Schließen des Fensters den Server mit
`Kill`, ohne dass MeshShare seinen Index speichern konnte.

Geprüft: Build ohne Warnungen; Probelauf mit MeshShare (Temp-Ordner): fremde Herkunft 403, eigene beendet mit Code 0,
`index.json` beim Beenden geschrieben. Nicht geprüft: das Tray-Menü selbst (am Bildschirm), „Displays ▸“ aus dem Tray.

### Stand am 2026-11-21

Im Hub laufen SYS, Display, MeshShare und LLM in einem Prozess; der Starter steht als Dienst daneben und startet nur noch
den Hub. Offen: „Settings“ je Modul (noch kein Modul hat eine eigene Einstellungsseite), StykkerCMD (noch ohne Web),
das LLM-BIN (`BIN\StykkerLLM` war vom anderen PC gesperrt), ein echtes Handy und ein Viewer im Netz.

### Nach der Prüfung durch zwei Agents (2026-11-21)

- **Gerät für LLM nur noch fürs Hub-Fenster:** Vorher legte jeder Aufruf von `/hub` ohne Cookie ein neues Gerät
  „This PC (hub)“ an (Admin in LLM) – auch für jede fremde Webseite im Browser. Jetzt legt der Server bei jedem Start
  `hub-window.<port>.key` neben `pairing.dat` (`HubWindowKey`); nur das Fenster liest die Datei und öffnet
  `/hub/window?key=…`, das ein Gerät anlegt (ein neues ersetzt die alten) und auf `/hub?window=1` weiterleitet. Ein
  Browser bekommt keines; LLM zeigt dort seine Anmeldeseite.
- **Tray „Open“ bei offenem Fenster** holt es nach vorn (vorher staute sich der Auftrag, bis das Fenster zu war).
- **Beenden:** das Fenster wartet aufs Ende des Server-Prozesses statt auf den Port (siehe „Fenster und Tray“).
- **Ablösen ohne Programmnamen:** Die Zentrale setzt `Local\Stykker.Quit.<id>`; Server und Fenster von SYS, MeshShare
  und LLM hören darauf (`StandaloneApps.ListenForQuit`) und beenden sich sauber. Hält nach 10 s noch ein Prozess den
  Port des Werkzeugs, wird genau dieser beendet (`PortOwner`). Display beendet nichts mehr (kein Port), es wartet nur
  und meldet. Hat schon eine andere Zentrale das Modul (Probelauf neben der echten), wird nichts abgelöst.
- **`--no-takeover`** wirkt jetzt auch für SYS und Display.
- Klein: Display merkt einen Wunsch erst nach dem Schalten (der letzte Monitor blieb sonst als „aus“ gemerkt); der
  Frame der Zentrale hat `sandbox` ohne `allow-top-navigation` (ein Dienst im Frame kann die Zentrale nicht wegleiten).
