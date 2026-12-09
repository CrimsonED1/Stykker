# NT4PROZ: Prozessdaten dauerhaft von der Maschine zum Server

`NT4PROZ.EXE` läuft auf dem NT-4-Rechner (oder XP-Rechner) an der Maschine. Es liest im Takt Werte wie
Spindeldrehzahl, Vorschub, Override, Programm und Status und schickt sie per HTTP an den Blazor-Server (`../blazor`).
Der Server legt sie ab und zeigt sie live unter `/nt4/daten`.

**Stand:** Das ist ein Gerüst. Alles außer der echten Steuerung ist gebaut und getestet. Die Anbindung an die 840D
folgt den alten Unterlagen (NCDDE per DDE) und muss an einer Maschine geprüft werden (siehe unten).

## Quelle der Werte

Die Bediensoftware der 840D (MMC / HMI Advanced auf MMC 103 bzw. PCU 50) spricht über ihren DDE-Server **NCDDE**
mit der Steuerung. Andere Programme können sich als DDE-Client anhängen und NC-Variablen lesen. Das macht
`NT4PROZ.EXE`, ohne selbst mit der Steuerung zu reden und ohne etwas zu schreiben (nur `XTYP_REQUEST`).

- `[Quelle] Dienst` und `Thema`: nach den alten Unterlagen `ncdde` und `ncu`. Das Thema ist der Name der
  NC-Verbindung, der in `MMC.INI` bzw. `NETNAMES.INI` steht.
- `[Werte]`: ein Eintrag pro Wert, `Name=Item` oder `Name=Item|Totband`. Die Items haben die Form der
  NC-Variablenliste, z. B. `/Channel/Spindle/actSpeed[u1,1]` (u1 = Kanal 1, 1 = Spindel 1).
  Die Liste in `NT4PROZ.example.ini` stammt aus der Variablenliste und ist **nicht an einer Maschine geprüft**.
- `[Quelle] Art=SIM` liefert simulierte Werte zum Testen ohne Steuerung.

Der Sammler muss in derselben Windows-Sitzung wie die Bediensoftware laufen (Autostart des angemeldeten Benutzers,
kein Dienst). DDE geht nur innerhalb einer Sitzung.

## Bedienung

| Aufruf | Zweck |
|---|---|
| `NT4PROZ.EXE` | sammeln und senden, ohne Fenster (für den Autostart) |
| `NT4PROZ.EXE -once` | alle Werte einmal lesen und anzeigen, mit DDE-Fehler pro Wert |
| `NT4PROZ.EXE -probe` | DDE-Dienste und -Themen auf dem Rechner suchen, eingestellte Werte testweise lesen, INI-Dateien der Bediensoftware auflisten. Bericht in `NT4PROZ-SUCHE.TXT` neben der EXE |
| `NT4PROZ.EXE -stop` | laufenden Sammler beenden |

Ohne Umleitung (`> datei.txt`) zeigen `-once` und `-probe` das Ergebnis in einem Meldungsfenster.
Es läuft immer nur ein Sammler gleichzeitig.

## Erster Schritt an der Maschine

1. `NT4PROZ.EXE`, `NT4PROZ.INI` (aus der Vorlage) in einen Ordner kopieren, z. B. `C:\PROZESS`.
2. `NT4PROZ.EXE -probe` starten, am besten bei stehender Maschine. Der Rundruf fragt alle DDE-Programme
   auf dem Rechner, das ist harmlos, aber nicht nötig während der Bearbeitung.
3. `NT4PROZ-SUCHE.TXT` mitbringen. Darin steht, unter welchem Dienst und Thema NCDDE antwortet, welche der
   eingetragenen Items Werte liefern und was in `MMC.INI`/`NETNAMES.INI` steht. Danach lassen sich Dienst, Thema
   und Items in der INI richtigstellen.

## Ablauf

1. **Lesen** (Hauptthread): alle `Lesen` ms alle Werte per DDE. In die Pufferdatei kommt eine Zeile
   `JJJJMMTThhmmssmmm;Name=Wert;...` mit den geänderten Werten. Mit Totband zählt eine Zahl erst als geändert,
   wenn sie sich mindestens um so viel vom zuletzt gesendeten Wert unterscheidet (Festkomma, drei Nachkommastellen,
   keine Gleitkommazahlen). Alle `Vollbild` Sekunden und nach jeder Unterbrechung kommen alle Werte.
   Nicht lesbare Werte stehen als `?`.
2. **Puffer**: `PUFFER.DAT` wird nur angehängt. `PUFFER.DAT.POS` hält fest, bis wohin der Server bestätigt hat.
   Fällt das Netz oder der Server aus, wächst der Puffer bis `MaxPufferMB`. Ist er voll, werden neue Werte
   verworfen und als `_verloren=<Anzahl>` gemeldet.
3. **Senden** (eigener Thread): höchstens 32 KB ganze Zeilen pro Anfrage an `POST /nt4/api/data`. Erst nach dem
   `OK` des Servers rückt die Position vor. Ist alles gesendet, wird der Puffer geleert und bekommt eine neue Id.
   Bei Ausfall wird seltener versucht (bis einmal pro Minute).
4. **Verbindung zu NCDDE**: Wird die Bediensoftware beendet, merkt der Sammler das auch ohne Abmeldung,
   meldet `_dde=0`, versucht alle 10 s neu und meldet `_dde=1`, sobald NCDDE wieder antwortet.

Eigene Meldungen beginnen mit `_`: `_start` (Version), `_dde` (Quelle 1/0), `_verloren`.
Das lokale Protokoll (`[Ablage] Protokoll`) wird bei 512 KB in `.OLD` umbenannt.

## Server (`/nt4/api/data`)

Zugang mit denselben Maschinennamen und Schlüsseln wie NT4DNC (`Dnc:Machines`).

| Anfrage | Bedeutung |
|---|---|
| `POST /nt4/api/data` | Zeilen wie oben. Header `X-Nt4-Clock` (Uhr der Maschine beim Senden), `X-Nt4-Buffer` (Puffer-Id), `X-Nt4-Offset` (Position im Puffer). Antwort `OK <Ende> <Zeilen> <ungültig>` |
| `GET /nt4/api/data/latest` | letzte Werte als Text, `MASCHINE;Name;Wert;JJJJMMTThhmmss`, `?m=` für eine Maschine |
| `GET /nt4/daten` | Live-Seite, aktualisiert alle 2 s, läuft auch im NT-4-Browser |

- **Doppelte Daten:** Geht ein `OK` unterwegs verloren, schickt der Client dieselben Bytes noch einmal.
  Der Server erkennt das an Puffer-Id und Position und speichert sie nicht doppelt.
- **Falsche Uhr:** NT-4-Rechner laufen oft mit falscher Uhr. Der Server vergleicht `X-Nt4-Clock` mit seiner Uhr
  und korrigiert die Zeiten (ab 2 s Abweichung, ganze Sekunden). Gespeichert werden beide Zeiten.
- **Ablage:** `prozess-daten/<MASCHINE>/JJJJMMTT.csv` mit `zeit;maschinenzeit;name;wert`. Eine Datenbank
  (MSSQL) kann das später ersetzen, die Schnittstelle bleibt gleich.
- Die Live-Seite und `latest` brauchen keinen Schlüssel, wie die anderen `/nt4`-Seiten. Nur im Maschinennetz
  betreiben.

## Bauen

Wie NT4DNC: ClangCL mit MSVC 14.38, `-march=pentium-mmx`, EnlyzeWinCompatLib.

```
MSBuild nt4-prozess.vcxproj /p:Configuration=Release /p:Platform=Win32 /p:LibBuildRoot=<Ordner mit Release\EnlyzeWinCompatLib\bin>
MSBuild test\fake-ncdde.vcxproj /p:Configuration=Release /p:Platform=Win32 /p:LibBuildRoot=<...>
```

`llvm-objdump -d NT4PROZ.exe` zeigt dieselben 506 SSE-Stellen wie NT4DNC (nur CRT-Teile mit CPU-Prüfung).

## Test ohne Maschine: FAKENCDDE

`test/FAKENCDDE.EXE` meldet sich als DDE-Server `ncdde|ncu` und liefert für jedes Item, das mit `/` beginnt,
einen Wert aus der Uhr. Items mit `unbekannt` im Namen lehnt er ab. Fenster schließen = Server weg.

## Getestet (11.11.2026)

**Windows-11-Host:** SIM und DDE gegen FAKENCDDE, abgelehntes Item, `-probe`, harter Abbruch von NCDDE
(erkannt, nach Neustart wieder verbunden), Server 30 s aus (Puffer wächst, danach vollständig nachgeschickt, keine
Lücke, nichts doppelt), dieselben Bytes zweimal gesendet (nicht doppelt gespeichert), kaputte Zeilen
(gezählt und übersprungen), falscher Schlüssel (401), falsche Uhr (korrigiert).

**NT 4.0 SP6 (VirtualBox-VM):** `-once`, `-probe` (Rundruf findet `ncdde|ncu`), Sammler mit FAKENCDDE an den
Server im LAN, NCDDE geschlossen und wieder gestartet (`_dde=0` / `_dde=1`), Server-Neustart ohne Datenverlust,
`-stop`. Die Uhr der VM stand 13 Tage zurück, der Server hat die Zeiten korrigiert.

**Noch nicht geprüft:**
- Alles an einer echten 840D: ob NCDDE unter `ncdde|ncu` antwortet, wie die Items auf eurer HMI-Version heißen,
  in welchem Format die Werte kommen (Dezimalpunkt oder -komma, Einheiten) und wie schnell NCDDE bei vielen Werten
  antwortet. Erster Schritt: `-probe` an der Maschine (siehe oben).
- Ohne TLS geht alles im Klartext übers Netz. Nur in einem abgetrennten Maschinennetz einsetzen.
