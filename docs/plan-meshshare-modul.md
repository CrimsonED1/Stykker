# Plan: StykkerMeshShare als Modul im Hub (M4)

Stand 2026-11-21 · Entwurf, nichts gebaut · gehört zu [plan-hub-module.md](plan-hub-module.md) (Schritt M4)

## 1. Ziel

MeshShare läuft im Prozess von `StykkerHub-Server.exe`, wie SYS und Display: keine eigene Exe, wenn der Hub läuft,
dieselben Einstellungen und derselbe Datenordner. Die App `StykkerMeshShare` (Fenster und Server) bleibt eigenständig
nutzbar (Entscheidungen A, 1, 2, 3 in `plan-hub-module.md`).

## 2. Ist-Stand

Aus dem Code geprüft am 2026-11-21 (`meshshare/src/StykkerMeshShare.Server`).

| Teil | Wie heute | Was im Hub anders sein muss |
|---|---|---|
| Port 17404 | Web, Oberfläche, API **und** Abgleich (`/mesh/hello`, `/mesh/changes`, `/mesh/file`, `/mesh/wait`); UDP-Suche auf derselben Nummer | Andere PCs (auch ältere Versionen) und die Web-App am Handy erwarten **alles unter der Wurzel von 17404**. Der Port bleibt und antwortet wie heute. |
| HTTPS 17444 | `tailscale serve` leitet auf 17404 | bleibt, zeigt weiter auf 17404 |
| Zugang | `NetworkAccess`: diese Maschine, Heimnetz (private Adressen), Tailscale; Host-Regel. **Keine Kopplung.** Ordner, PC-Liste, Löschen bestätigen nur an der Maschine | Auf 17404 unverändert. Unter 17400 gilt die Kopplung der Zentrale (Rolle je Modul). |
| Oberfläche | `Home.razor` (statisch), `wwwroot/js/*.js`, `app.css`, Manifest und Symbole für die Web-App | 20 absolute Pfade (`/api/…`, `/api/download?…`, `/icons/…`) werden relativ, wie bei SYS |
| Dienste | `MeshNode`, `ServerSettings`, `FolderWatcher` und `PeerManager` als Hintergrunddienste | im Hub registrieren; Start und Ende mit dem Hub |
| `/api/shutdown` | beendet den Server | würde im Hub **die ganze Zentrale** beenden: im Modul abschalten |
| Tray | eigenes Symbol mit „Open the shared folder“ und Hinweisen (`TrayNotices`) | im Hub-Tray: Untermenü „MeshShare“, Hinweise über der Hub-Tray |
| Datenordner | `%APPDATA%\Stykker\MeshShare` (`--data-dir`) | derselbe (Pflicht, Entscheidung 3) |
| Ein Server je Port | `ToolHost.ClaimPort("StykkerMeshShare", 17404)` | der Hub hält denselben Anspruch, sonst startet die App einen zweiten Abgleich |

## 3. Aufbau

Wie bei SYS:

- **`meshshare/src/StykkerMeshShare.Web`** (neu): Seite (`Home.razor` über `HtmlRenderer`), Skripte, Stil, Manifest,
  Symbole (eingebettet), `MeshEndpoints`, `UiEndpoints`, `NetworkAccess`, Dienste (`MeshWeb.AddServices`,
  `MeshWeb.Map`) und `MeshShareModule : IStykkerModule`.
- **`StykkerMeshShare.Server`** wird eine dünne Hülle um `MeshWeb`, unter `/` auf 17404 wie heute.
- **Modul-Id `meshshare`**, Pfad `/meshshare/`. Nicht `mesh`: `/mesh/…` ist der Abgleich zwischen den PCs.

### 3.1 Zwei Türen in einem Prozess

Der Hub öffnet zusätzlich Port 17404. Neu in der Schnittstelle: `IStykkerModule.ExtraPorts` (Liste von Ports), der Host
nimmt sie in `UseUrls` auf (`*` oder `127.0.0.1`, wie heute bei MeshShare: `--local-only` = nur Loopback).

- **Auf 17404:** alles wie heute, unter der Wurzel, mit `NetworkAccess` (ohne Kopplung). Umgesetzt mit einer Weiche vor
  der Zugangsprüfung des Hub: Anfragen auf Port 17404 gehen in einen eigenen Zweig (`app.MapWhen(port == 17404, …)`)
  mit `NetworkAccess`, `MeshEndpoints` und `UiEndpoints` unter `/`. Die Prüfung der Zentrale (`PairingGate`) sieht
  diese Anfragen nicht.
- **Auf 17400 unter `/meshshare/`:** dieselbe Oberfläche und API, hinter `PairingGate` mit der Rolle für `meshshare`.
  Der Abgleich `/mesh/…` ist dort **nicht** eingehängt (andere PCs sprechen nur 17404).
- Die Regeln „nur an der Maschine“ (Ordner, PC-Liste, Löschen bestätigen) bleiben auf beiden Türen gleich
  (`NetworkAccess.IsLocal`).

### 3.2 Kachel und Aktionen

- Kachel: Abgleich läuft / pausiert / sendet (Fortschritt), PCs online, Größe des Ordners, zurückgehaltene Löschungen
  als `warn`.
- Aktionen: „Sync“ an/aus (wie `/api/sync-pause`), „Open folder“ (nur an der Maschine).

### 3.3 Ablösen der App

- Beim Start des Moduls: Marke `Local\Stykker.InHub.meshshare`, dann `StandaloneApps.Close(["StykkerMeshShare-Server",
  "StykkerMeshShare"])`. Erst danach öffnet der Hub 17404 – sonst ist der Port belegt.
- **Reihenfolge im Host:** Die Ports werden beim Bauen der Web-Anwendung festgelegt, das Ablösen muss also **vor**
  `app.StartAsync` fertig sein (bis 10 s). Neu in der Schnittstelle: `IStykkerModule.PrepareAsync`, vom Host vor dem
  Start aufgerufen.
- Die App sieht die Marke und startet nicht (Server: Hinweis, Fenster: zeigt die Zentrale auf MeshShare).

## 4. Prüfung

| Fall | Erwartung |
|---|---|
| Ein PC (dieser), Hub mit Modul | `/meshshare/` im Frame, Dateien, Hochladen, Herunterladen; Kachel mit Werten |
| Zwei Server auf einem PC (`--local-only`, zweiter Datenordner im Temp-Ordner, `--peer 127.0.0.1:<port>`) | Der Hub-Modul und eine eigenständige Testinstanz gleichen eine Datei in beide Richtungen ab |
| Alter Abgleich | eine Testinstanz der **vorigen** Version (aus `git worktree` gebaut) gleicht mit dem Hub-Modul ab |
| Handy-Web-App | `http://<PC>:17404/` zeigt die Oberfläche wie vorher (vom PC über seine Netzadresse geprüft) |
| Viewer | unter `/meshshare/` als Viewer: hochladen und löschen 403 |
| `/api/shutdown` unter `/meshshare/` | 404 |
| App lief vorher | wird abgelöst, Port 17404 danach beim Hub |
| Echter zweiter PC | **nur mit dir**: der Abgleich mit dem anderen PC läuft weiter |

Tests: `MeshShare.Tests` grün; neue Tests für die Weiche (Port → Zweig) und dafür, dass `/mesh/…` auf 17400 nicht
erreichbar ist.

## 5. Risiken

- **Abgleich mit echten Daten:** Ein Fehler betrifft den geteilten Ordner auf allen PCs. Darum zuerst nur mit Temp-
  Ordnern, und der echte Ordner erst nach deiner Freigabe.
- **Ein Absturz des Hub** hält jetzt auch den Abgleich an. Der Starter startet der Hub neu (Entscheidung 5).
- **Zugang ohne Kopplung auf 17404** bleibt, wie er ist (Heimnetz und Tailscale). Das ändert dieser Schritt nicht; die
  Kopplung für MeshShare ist ein eigenes Thema.

## 6. Entscheidungen

| # | Frage | Empfehlung |
|---|---|---|
| **M-a** | Port 17404 im Hub mit eigenem Zweig (ohne Kopplung, wie heute)? | Ja; sonst brechen andere PCs und die Handy-App |
| **M-b** | Echter Ordner erst nach einem Lauf mit Temp-Ordnern und deiner Freigabe? | Ja |
| **M-c** | Hinweise von MeshShare (neue Dateien, Fehler) im Hub-Tray? | Ja, über ein Untermenü „MeshShare“ |
