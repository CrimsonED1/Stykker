# StykkerHub

Die Stykker-Zentrale: alle Stykker-Werkzeuge dieser Maschine in einem Prozess und unter einer Adresse, `http://127.0.0.1:17400/hub`. SYS (`/sys/`), Display (`/display/`) und MeshShare (`/meshshare/`, Abgleich wie bisher auf 17404) laufen als Module in der Zentrale; StykkerLLM läuft als zweite Web-Anwendung im selben Prozess auf seinem eigenen Port 17401 (Proxy 17500). Der Starter bleibt ein eigenes Programm und erscheint als Dienst. Die eigenständigen Apps bleiben; lädt die Zentrale ein Modul, bittet sie die laufende App, sich zu beenden, und eine App, die startet, während die Zentrale ihr Modul hat, öffnet stattdessen die Zentrale. `StykkerHub.exe` ist das Fenster mit dem Tray der Zentrale, `StykkerHub-Server.exe` der Server. Plan und Entscheidungen: [docs/plan-hub-module.md](../docs/plan-hub-module.md).

Zur Zentrale gehört auch der Live-Monitor für diese Maschine: Prozessor, Speicher, Grafik, Datenträger und Netzwerk. Teil der Stykker-Suite, aufgebaut auf dem gemeinsamen Design-System aus [`shared/design-system`](../shared/design-system/): dieselben Farben, Komponenten und beiden Themen (*Dark*, *Spacepunk Titan*).

Die Prozessliste steht in [StykkerSYS](../sys/README.de.md), dem Modul `/sys/` der Zentrale.

![StykkerHub, Thema Dark](docs/screenshots/hud-dark.jpg)

![StykkerHub, Thema Spacepunk Titan](docs/screenshots/hud-titan.jpg)

Die Oberfläche ist ein Instrumentenfeld, keine Tabelle: jede Zahl steht in einer Festbreiten-Schrift mit gleich breiten Ziffern, jeder Zustand trägt ein Zeichen neben der Farbe, und die Kurven bewegen sich nur, wenn sich die Daten bewegen.

## Was sie zeigt

- **Prozessor**: Gesamtlast, die Fünf-Minuten-Kurve und jeder Kern hinter einer **zugeklappten Zeile**. Zugeklappt nennt sie den vollsten Kern; ein Klick öffnet die Balken, die nur gebaut werden, solange sie offen sind.
- **Speicher**: belegter und gesamter RAM sowie die Commit-Auslastung.
- **Grafik**: Auslastung, VRAM, Temperatur, Leistung gegen das Limit, Takt von Grafik und Speicher (NVIDIA über `nvml.dll`) und die Aufteilung der Last auf die Engines (3D, Compute, Copy, Video-Decode, Video-Encode) als gestapelter Balken mit Legende. Ohne `nvml.dll` (Intel- oder AMD-Grafik) kommen Auslastung, Engine-Aufteilung und belegter Speicher aus den Windows-GPU-Zählern; Temperatur, Leistung, Takte und Gesamtspeicher zeigen dann `–`.
- **Datenträger und Netzwerk**: Lesen/Schreiben und Empfangen/Senden als **Balken**. Jede Zeile zeigt den Wert gegen den Höchstwert der Sitzung (`10,6 MB/s / 23,8 MB/s`). Summen über alle physischen Laufwerke und alle aktiven Adapter.

## Die Zentrale

Die Zentrale ist die eine Adresse für die Stykker-Werkzeuge dieser Maschine: `/hub` auf dem Port des Monitors, standardmäßig `http://127.0.0.1:17400/hub`.

- **Leiste.** Eine Leiste oben nennt die Module und ist immer da. Im Fenster (`StykkerHub.exe`) ist sie die Titelleiste: ziehen verschiebt das Fenster, Doppelklick maximiert, rechts –, □, ✕ (✕ legt das Fenster ins Tray; die Zentrale läuft weiter).
- **Übersicht.** Ohne gewähltes Modul zeigt die Zentrale diesen PC live (Prozessor, Grafik, Speicher mit Kurve, Netz und Datenträger; ein Klick öffnet den Monitor) und darunter je Modul eine Kachel mit seinen Werten und Aktionen (etwa ein Schalter je Monitor). Module laufen immer; ein Zustand erscheint nur, wenn etwas nicht stimmt.
- **Frame.** Ein gewähltes Modul öffnet sich im Frame unter der Leiste. Die Wahl steht in der Adresse (`#sys`); ein Neuladen bleibt also beim selben Modul. Ein Dienst, der nicht antwortet, kommt nicht in den Frame: an seiner Stelle steht ein Hinweis mit „Try again“, und sobald er antwortet, erscheint er.
- **Keine Verbindung.** Antwortet die Zentrale selbst nicht, bleibt der letzte Stand stehen, die Leiste zeigt „Not connected“, und die Seite fragt alle 3 Sekunden nach. Eine Seite im Hintergrund fragt nichts.
- **MiniApps öffnen sich in Edge.** Das Fenster zeichnet ohne Grafikkarte; für Spiele ist das zu langsam. Ein fremder Dienst mit der Id `miniapps` oder einer Adresse unter `/miniapps` öffnet sich darum in Microsoft Edge, wenn man ihn im Fenster wählt (ohne Edge im Standardbrowser). Im Browser, am Handy und in einem Fenster mit `--gpu` gilt sein `kind` wie bei jedem anderen Dienst.
- **Module** kommen aus `%APPDATA%\Stykker\stykker.json`:

  ```json
  { "modules": [ { "id": "home", "name": "StykkerHome", "url": "http://127.0.0.1:8123", "external": true, "kind": "link" } ] }
  ```

  Die Stykker-Werkzeuge selbst sind in die Zentrale eingebaut (die Liste steht im Code); die Datei fügt nur fremde Dienste und Host-Namen hinzu. `kind` ist `link` (öffnet in einem neuen Tab), `frame` (im Frame) oder `forward` (siehe unten). Der Monitor ist immer da.
- **Weitergeleitete Dienste.** Ein fremder Eintrag mit `port` und `target` läuft anderswo auf diesem PC, und die Zentrale leitet ihn weiter: die Zentrale hört auf `port`, die Weiterleitung geht nur an `target`. Das Ziel muss dieser PC sein: `127.0.0.1`, `localhost`, eine IPv4-Adresse dieses PCs oder ein Name aus `"hostNames"`; `http` und `https` sind beide erlaubt. Alles andere wird abgelehnt, und der Eintrag bekommt dann keine Weiterleitung. Die Adresse im Beispiel ist ein Platzhalter:

  ```json
  { "id": "qwen", "name": "Qwen Code", "external": true, "port": 17450, "target": "http://192.0.2.10:16001", "token": "…" }
  ```

- **Token im Eintrag.** `token` ist das Geräte-Token, das der Dienst der Zentrale gegeben hat (siehe „Dienste in Geräte“ unten). Es steht im Klartext in `stykker.json`, bewusst so. Die Zentrale setzt es in jede weitergeleitete Anfrage, nie in eine Antwort, nie in `/api/hub` und nie ins Log. Ohne Token wird ohne Token weitergeleitet.
- **Ist der Dienst erreichbar?** Bei jeder Anfrage prüft die Zentrale, ob `target` antwortet, und sie liest den Eintrag neu aus `stykker.json`, wenn sich die Datei ändert. Eine neue Adresse oder ein neues Token wirkt darum sofort, ohne Neustart. Antwortet `target` nicht, oder ist der Eintrag weg, kommt `503` mit dem Text „Qwen Code is not running. Start the Qwen Code desktop app on the PC.“ (bei anderem Namen der Name des Eintrags). `/api/hub` meldet dann `up: false`. Der Grund steht im Log, aber nur einmal je Wechsel. Ein neuer oder geänderter `port` wirkt erst nach einem Neustart der Zentrale.
- **Dienste in „Devices“ (nur an diesem PC).** Die Seite „Devices“ (`#devices`, Knopf oben rechts) listet die Dienste: die Adresse, ob ein Token gesetzt ist, und ob die Weiterleitung läuft. „Forward a program“ nimmt einen Namen, eine Id, den Port, auf dem die Zentrale öffnet (Vorschlag: der nächste freie ab 17450), und die Local-Control-URL, die das Programm zeigt. Die Zentrale tauscht das Geheimnis aus der URL gegen ein eigenes Geräte-Token, schreibt den Eintrag und verlangt einen Neustart. „Replace URL“ nimmt eine neue URL und behält das Geräte-Token, wenn das Programm es noch kennt. „Remove“ nimmt den Eintrag heraus; sein Port schließt sich beim nächsten Neustart. Das Gerät bleibt in der Geräteliste des Programms, dort unter dem Namen „Stykker hub“: auch dort entfernen.
- **Local Control, Schritt für Schritt.** In der Desktop-App von Qwen Local Control einschalten. Solange es an ist, hält Qwen den PC wach, und Qwen ist dann im Netz direkt erreichbar, geschützt durch seine eigene Kopplung. Die URL kopieren (`http(s)://<Adresse>:<Port>/#token=…`), unter „Services“ in der Zentrale einfügen und die Zentrale neu starten.
- **Kommentare in `stykker.json`.** Schreibt die Zentrale die Datei (Dienst eintragen, ersetzen oder entfernen), schreibt sie die ganze Datei neu: alle übrigen Einträge und Felder bleiben, Kommentare in der Datei gehen verloren. Eine Datei, die kein gültiges JSON ist, wird nicht angefasst.
- **Kein Start durch die Zentrale.** Ein Feld `start` in `stykker.json` wird nicht mehr ausgeführt; die Zentrale schreibt einmal ins Log, dass es ignoriert wird. Den Dienst startet die Desktop-App des Dienstes selbst.
- **Wer einen weitergeleiteten Dienst sieht und öffnet.** Wie jeder fremde Eintrag ist er nur an diesem PC und für Geräte mit der Rolle `admin` für dieses Modul aufgeführt. Die anderen sehen ihn nicht in der Leiste. Eine Anfrage an ihn von einer fremden Seite bekommt `403`, auch von einem Admin-Gerät.
- **Host-Name.** Die Weiterleitung antwortet nur unter einer IP-Adresse, `localhost`, dem Namen dieses PCs oder dem Namen mit der eigenen DNS-Endung dieses PCs. Jeder andere Host-Name bekommt `403`, auch von diesem PC und mit passender `Origin`. So scheitert DNS-Rebinding: Eine Webseite, deren Name auf `127.0.0.1` zeigt, erreicht den Dienst über diesen Namen nicht. Ein Name wie `<PC-Name>.<andere Domain>` ist ebenfalls abgewiesen, weil die Domain jedem gehören kann. Tailscale-Namen (`<PC>.<Tailnet>.ts.net`) sind abgewiesen, außer die DNS-Endung des PCs ist dieses Tailnet. Namen aus `"hostNames"` auf oberster Ebene von `stykker.json` sind ebenfalls erlaubt, etwa ein Tailscale-Name: `"hostNames": ["pc.example.ts.net"]`. Nur einfache DNS-Namen, keine Platzhalter.
- **Kleine Bildschirme.** Am Handy und in der installierten App ist die Leiste schmal, bleibt aber oben.
- **Thema.** Der Knopf in der Leiste wechselt wie im Monitor zwischen *Dark* und *Spacepunk Titan*. Der Frame folgt sofort.
- **Als App installieren.** Die Zentrale hat ein Web-App-Manifest (`/manifest.webmanifest`, eigenständig angezeigt, Start bei `/hub`), mit dem der Browser sie installieren kann.
- **Eigene Module im Frame.** Hub und SYS zeigen sich im Frame ohne eigene Marke und im Thema der Zentrale: die Zentrale hängt `?embed=1&theme=…` an ihre Adresse. Ein fremder Dienst behält sein Aussehen.

## Zugang aus dem Netz

Standardmäßig erreicht niemand außerhalb dieses PCs StykkerHub oder StykkerSYS. Der Zugang aus dem Netz ist ein eigener, zweiter Schritt.

- **Dieser PC ist Admin.** Anfragen von dieser Maschine kommen ohne Code herein und gelten als `admin`. Das gilt für StykkerHub und StykkerSYS.
- **Netzschalter.** Das Netz ist standardmäßig aus. Der Schalter steht in der Zentrale unter „Network access“, mit den Knöpfen „Turn on“ und „Turn off“. Der Server öffnet seinen Port nur dann im Netz, wenn der Schalter beim Start des Programms an ist; sonst hört er nur auf `127.0.0.1`. Ein Umschalten wirkt deshalb nach dem nächsten Start der Zentrale, wie sie auch sagt (und eines StykkerSYS, das für sich läuft). Bis dahin sagt „Add a device“, dass zuerst das Netz eingeschaltet werden muss. Ausschalten sperrt Anfragen von außen sofort; der Port bleibt bis zum nächsten Start offen.
- **Code.** Ist der Schalter an, zeigt die Zentrale unter „Add a device“ den Code und die Adressen dieses PCs mit Port und `/hub`. Der Code hat sechs Ziffern, angezeigt als `482 913`. Er gilt zehn Minuten und funktioniert einmal. Nach fünf Fehlversuchen zeigt der PC einen neuen. „New code“ ersetzt ihn sofort.
- **QR-Code.** Ist der Schalter an und der Port offen, zeigt die Zentrale unter „Add a device“ einen QR-Code für eine ihrer Adressen. Zur Wahl stehen die Adressen dieses PCs und die Namen aus `hostNames` in `stykker.json`; vorgegeben ist die erste. Der Code führt zu `http://<Adresse>:<Port>/pair?code=…`, ein Handy, das ihn scannt, meldet sich also sofort an. Das Bild wird neu geholt, wenn der Code wechselt. Ohne Schalter oder mit geschlossenem Port gibt es keinen QR-Code, nur den Hinweis.
- **Andersherum.** Auf der Anmeldeseite kann ein Gerät statt eines Codes seine eigenen sechs Ziffern zeigen: „Show a code on this device instead“. Die Zentrale listet es unter „Waiting devices“ mit Name, Modul, Ziffern und Restzeit. „Approve“ macht das Gerät in dem Modul, an dem es angefragt hat, zum `admin`, „Approve as viewer“ zum `viewer` dort, „Deny“ lehnt es ab. Das Gerät öffnet danach die Zentrale selbst. Eine Anfrage gilt zehn Minuten; acht können gleichzeitig warten, eine neunte wird abgewiesen.
- **Anmeldung.** Ein Gerät gibt den Code auf der Anmeldeseite `/pair` ein (oder scannt den QR-Code). Danach hält es das Cookie `stykker_device`: `HttpOnly`, `SameSite=Lax`, 730 Tage gültig. Das Token wandert nur in dieses Cookie, nie in den Körper einer Antwort. Das Attribut `Secure` wird nur bei HTTPS gesetzt. Geräte und Codes stehen in `%APPDATA%\Stykker\pairing.dat`, die Windows für den angemeldeten Benutzer schützt. Gespeichert wird nur ein Hash des Geräte-Tokens.
- **Rollen.** Jedes Gerät hat je Modul eine Rolle: `admin` oder `viewer`. Angemeldet an einem Modul ist es dort `admin`, in jedem anderen Modul `viewer`. In der Geräteliste der Zentrale ändert man die Rolle je Modul (Gerät aufklappen; eine Zeile je Modul, etwa „Monitor“, „SYS“, „LLM“ und „Qwen Code“) oder entfernt das Gerät. Ein weitergeleiteter Dienst hat keine eigene Anmeldeseite; ein Gerät ist dort nur `admin`, wenn der PC es so einstellt.
- **Was die Rollen ändern.** In StykkerSYS darf `admin` Prozesse beenden und Prioritäten setzen; `viewer` sieht nur zu (siehe [StykkerSYS](../sys/README.de.md#wer-was-darf)). Der Monitor hat keine Aktion; dort ändert die Rolle bisher nichts. Bei einem weitergeleiteten Dienst entscheidet die Rolle, ob sein Frame sich öffnet: `admin` kommt durch, `viewer` bekommt `403`. Die Einstellung steht in der Geräteliste unter der Spalte des Dienstes.
- **Wer verwaltet.** Netzschalter, Code, QR-Code, wartende Geräte und Geräteliste lassen sich nur an diesem PC bedienen, und nur von der Zentrale selbst aus. Ein Gerät im Netz sieht weder Code noch Geräteliste; seine Anfrage danach bekommt nur `local: false`.
- **Ohne Anmeldung aus dem Netz.** Ist der Schalter an, brauchen diese Wege kein Gerät: `/api/ping`, `/manifest.webmanifest`, die Symbole `/hub-icon…` und die Anmeldeseite `/pair` mit ihren beiden Aufrufen für den umgekehrten Weg (`/pair/request`, `/pair/poll`). Alles andere braucht ein gültiges Gerät. Ein API-Aufruf oder eine Anfrage außer GET bekommt `401`; jede andere GET-Anfrage, auch eine Seite, wird zu `/pair` umgeleitet. Ist der Schalter aus, bekommen Anfragen von außen `403`, auch für diese Wege.
- **Host-Name.** Jede Anfrage an StykkerHub und StykkerSYS muss eine IP-Adresse, `localhost` oder den Namen dieses PCs nennen (mit oder ohne seine eigene DNS-Endung). Jeder andere Host-Name bekommt `403`, auch von diesem PC. So scheitert DNS-Rebinding.
- **Fremde Seiten können den Monitor nicht einbetten.** Seine Seiten erlauben das Einbetten nur durch sich selbst (`frame-ancestors 'self'`). Keine andere Website kann sie im Frame zeigen.
- **Rahmen für weitergeleitete Dienste.** Die Zentrale entfernt den Header `X-Frame-Options` aus der Antwort eines weitergeleiteten Dienstes und setzt `frame-ancestors` auf die eigene Adresse der Zentrale. Der Dienst lässt sich dann im Frame der Zentrale zeigen, in keinem fremden.
- **Kein HTTPS.** Das Cookie wandert im Klartext durchs Netz. Den Netzzugang deshalb nur im eigenen Netz oder über ein VPN nutzen.

## Aufbau

| Pfad | Was es ist |
|---|---|
| `src/StykkerHub.Core/` | Das Modell (`Samples.cs`), die Messung (`MetricsSampler`) und der Dienst (`HudService`, eine Messschleife aus `shared/`). Kennt kein Betriebssystem. |
| `src/StykkerHub.Platform.Windows/` | Die Windows-Seite: CPU und Speicher (`kernel32`, `ntdll`), GPU (`nvml.dll`), Datenträgerdurchsatz (`pdh.dll`), Netzwerkzähler. Jeder Teil ist verzichtbar: fehlt einer, zeigt sein Wert `–`. |
| `src/StykkerHub.Server/` | Blazor Server auf `http://127.0.0.1:17400`, mit Tray-Symbol. Liefert den Monitor, die Zentrale unter `/hub` und `/api/snapshot`. Nur an diesem PC, außer der Netzschalter ist beim Start an (siehe [Zugang aus dem Netz](#zugang-aus-dem-netz)). Leitet die fremden Dienste aus `stykker.json` weiter (`ServiceForwarding.cs`; die Regeln stehen in `shared/…/Web/ServiceProxyRules.cs`). |
| `src/StykkerHub.UI/` | `StykkerHub.exe`, das Photino-Fenster (WebView2) um diese Seiten. |
| `tests/StykkerHub.Tests/` | Tests für das, was ohne laufenden Server geht, etwa die Kacheln von LLM und Starter. Meldet sich der Testhost nicht, siehe Build im README im Wurzelverzeichnis. |
| `../shared/` | `Stykker.Shared`: GPU-Zählerabfragen, PDH-Wrapper, Tray-Symbol, Design-System-Hosting, Messschleife. Siehe [dessen README](../shared/README.md). |
| `tools/shot.mjs` | Misst die gerenderte Seite (Werte, Farben, Geometrie, beide Themen) und schreibt die Bilder. |
| `tools/check-ui.mjs` | Verhaltensprüfungen der laufenden Seite: Kerne beim Start zugeklappt, Aufklappen zeigt je Kern eine Zeile, die Durchsatzbalken haben Breiten und Wert/Spitze-Text, keine Kennzahl läuft über ihre Spalte, die Grafikkarte meldet ihre Engine-Aufteilung. |
| `tools/check-proxy.mjs` | Prüft einen weitergeleiteten Dienst (Qwen Code) durchgehend: Zugangsregeln, Token, Frame, Stream, WebSocket, eigener Daemon und das Beenden mit der Zentrale. Siehe [Prüfen](#prüfen). |
| `tools/onepager.mjs` | Baut aus einem Entwurf eine eigenständige Seite, indem das Design-System eingebettet wird (für Artefakte). |
| `docs/` | Bilder, Design-Entwürfe und die Entscheidungsnotiz (`entscheidungen.md`). |

**Ohne Blick wird nichts gelesen.** Der Server belegt seinen Port und antwortet sofort, noch ohne eine einzige Messung. Die Schleife startet mit dem ersten Abruf von `/api/snapshot` und hält nach **15 Sekunden** ohne Abruf an. Die Seite fragt nur, solange sie sichtbar ist; ein geschlossenes oder verborgenes Fenster kostet also nichts. Nach einem Neustart beginnen die Differenzen (CPU-Zeiten, Durchsatzraten) von vorn, und der Verlauf fängt neu an, weil die älteren Punkte zu einem anderen Zeitfenster gehören. Die Schleife liegt im Dienst, nicht in der Seite, deshalb sieht jeder Betrachter denselben Messwert.

## Bauen und starten

```powershell
dotnet build StykkerHub.slnx -c Debug

# Fenster (startet den Server selbst, falls keiner läuft)
src\StykkerHub.UI\bin\Debug\net10.0\StykkerHub.exe

# nur der Server, im Browser
src\StykkerHub.Server\bin\Debug\net10.0\StykkerHub-Server.exe --port 17400
```

| Schalter | Wirkung |
|---|---|
| `--port <Zahl>` | Web-Port (Standard 17400) |
| `--no-tray` / `--no-browser` | kein Tray-Symbol / kein Browser beim Start |
| `--basic` | kein Systemzugriff: jeder Wert zeigt `–` |
| `--design-system <Ordner>` | woher das Design-System gelesen wird (siehe unten) |
| `--server <Pfad>` (Fenster) | der Server, der gestartet wird, wenn keiner läuft; sonst wird er neben dem Fenster oder im Build-Baum gesucht |
| `--gpu` (Fenster) | zeichnet über die Grafikkarte. Ohne den Schalter zeichnet das Fenster in Software, damit der Monitor nicht die GPU belegt, die er misst |
| `--pairing-file <Datei>` | die Kopplungsablage: Geräte, Code und Netzschalter. Standard `%APPDATA%\Stykker\pairing.dat` |
| `--hub-config <Datei>` | die Module der Zentrale statt `%APPDATA%\Stykker\stykker.json` (Probeläufe) |

## Das Design-System ist eine Quelle, keine Kopie

Die Stile sind in diesem Repository nicht kopiert. Der Server liefert sie unter `/ds` direkt aus `shared/design-system` der Monorepo, damit eine Änderung dort beim nächsten Laden wirkt, für die ganze Familie.

Ein veröffentlichter Hub bringt eine eigene Kopie mit: `dotnet publish` legt den Ordner als `design-system` neben das Programm, und diese Kopie gilt zuerst. Der Starter führt den Hub aus einer Kopie unter `%LOCALAPPDATA%` aus, wo die Monorepo nicht zu finden ist. Nach einer Änderung am Design-System also neu veröffentlichen.

Ohne diese Kopie findet das Programm den Ordner selbst. Es beginnt im eigenen Programmordner und geht aufwärts, bis es einen Ordner mit `shared/design-system/tokens.css` findet. Der erste Treffer gilt; das Programm muss dafür nur im Repo liegen. Findet die Suche nichts, nimmt das Programm einen festen Rückfallpfad aus dem Code; fehlt auch der, läuft die Seite ohne Stile, und die Konsole nennt den Ordner, in dem gesucht wurde.

Anderer Ort: `--design-system <Ordner>` oder die Umgebungsvariable `STYKKERHUB_DESIGN_SYSTEM`.

Verwendet werden: `tokens.css`, `components/bundle.css`, `components/bundle.js` (das Symbol-Sprite) und `assets/Logos/app-icon.png`. `wwwroot/app.css` enthält nur die wenigen Regeln, die das Design-System nicht hat.

Am 2026-10-08 kamen drei Symbole für diese App in den gemeinsamen Satz: `i-arrow-up` und `i-arrow-down` (Übertragungsrichtung) und `i-disk` (das Laufwerk). StykkerLLM und StykkerSYS bekommen sie ebenfalls. Achtung: `i-down` und `i-peak` sind **Trend**-Zeichen (eine Linie mit Knick), keine Richtungspfeile.

Zwei Layout-Regeln sind wichtig: `.mgrid` passt seine Spalten an die Karte an (`repeat(auto-fit, minmax(72px, 1fr))`), und ein leerer `.stack` oder `.legend` in der Seitenleiste braucht eine eigene `[hidden]`-Regel in `wwwroot/app.css`, weil die `display`-Regeln des Design-Systems das Attribut `hidden` überstimmen.

## Prüfen

Braucht Node.js und Google Chrome. Einmal `npm install` im Ordner `tools/`.

```powershell
# Bilder und Messwerte der laufenden Anwendung (Port 17400 muss antworten);
# --wait hält die Seite so viele Sekunden offen, damit die Prozessorkurve eine Form hat
node tools\shot.mjs --port 17400 --out docs\screenshots --name hub --wait 25

# Verhalten der laufenden Seite
node tools\check-ui.mjs --port 17400

# Kopplung: QR-Code und der umgekehrte Weg, ein zweiter Browser als Handy. Braucht eine Zentrale, die mit
# eingeschaltetem Netzschalter gestartet wurde, mit --pairing-file und --hub-config (siehe Kopf des Skripts)
node tools\check-pairing.mjs --port 8090

# ein weitergeleiteter Dienst (Qwen Code): braucht den gebauten Server und die cli.js von Qwen Code.
# Er startet eine eigene Zentrale und ein eigenes qwen serve auf 127.0.0.1, mit Temp-Ordnern und den
# Ports 8090, 8091, 8092, 41998 und 41999; beendet werden nur die Prozesse, die er selbst gestartet hat.
node tools\check-proxy.mjs --qwen-cli <Pfad zu cli.js>
```

`check-proxy` braucht außerdem Google Chrome, das es über Playwright startet. Sein Temp-Ordner wird nach einem bestandenen Lauf gelöscht und nach einem fehlgeschlagenen behalten.

Jeder Lauf von `shot` schreibt `hud-measure.json` (DOM-Messwerte, Konsolenprobleme, fehlgeschlagene Anfragen), die beiden Themen-Bilder, eine ganze Seite als PNG und ein kleines Prüfbild. Ein Lauf mit `problems: none` hat keine 404 und keinen Konsolenfehler. Die DOM-Messwerte sind die Prüfung; das Bild bestätigt sie nur.

Letzter Lauf am 2026-10-09: `check-ui` 18/18 Prüfungen bestanden, keine Probleme. Letzter Lauf am 2026-10-14: `check-proxy` 48/48 Prüfungen bestanden, `check-pairing` 13/13 Prüfungen bestanden.

## Design-Entwürfe

`docs/design/mockup-1.html` und `mockup-2.html` sind die Entwürfe von vor der Aufteilung. Sie zeigen noch die Prozesstabelle, die jetzt zu StykkerSYS gehört. Sie bleiben als Dokument der Gestaltung erhalten, nicht als aktueller Bildschirm. `mockup-2-onepager.html` ist derselbe Entwurf als eigenständige Seite (Design-System eingebettet), zum Veröffentlichen als Artefakt.

## Noch nicht gebaut

- **Durchsatz je Laufwerk und je Adapter.** Heute sind die Balken Summen über alle Laufwerke und Adapter.
- **Dauerbetrieb:** mit Windows starten und nur im Tray leben.
- **Eigenes Programm-Symbol** (`.ico`) und die drei Symbole, die dem Design-System noch fehlen (Temperatur, Leistung, Lüfter). Diese Werte tragen einen `title` statt eines Zeichens.
- **Entschieden am 2026-10-13:** die Oberfläche ist Web: Blazor, gezeigt in einem Photino-Fenster. Siehe [`docs/entscheidungen.md`](docs/entscheidungen.md).
- **Für Zentrale und Zugang fehlt noch:**
  - **HTTPS.** Ohne HTTPS wandert das Cookie im Klartext. Die Installation der Zentrale als App verlangt außerhalb von `localhost` in der Regel ebenfalls HTTPS.
  - **Prüfung am echten Handy.** Der Zugang aus dem Netz ist noch nicht an einem echten Handy geprüft, auch nicht über die Windows-Firewall hinweg. Der weitergeleitete Dienst ist von diesem PC über `127.0.0.1` und seine LAN-Adresse geprüft worden, mit einem Browser als Ersatz für das Handy.
  - **Ordentliches Beenden eines weitergeleiteten Dienstes.** Strg+C in der Konsole der Zentrale ist nicht geprüft; `check-proxy` beendet die Zentrale mit `taskkill`.
  - **Kopplung andersherum und QR-Code.** Das neue Gerät zeigt den Code, ein gekoppeltes Gerät gibt ihn frei. Das können die Seiten noch nicht, und einen QR-Code gibt es nicht.
  - **Service Worker.** Es gibt keinen. Das Manifest reicht zum Installieren; ohne Verbindung zeigt die App nichts.
