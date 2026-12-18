# Plan: Todo als Modul im Hub, mit Push aufs iPhone

Stand 2026-11-21 · Vorhaben, nichts gebaut · gehört zu [plan-hub-module.md](plan-hub-module.md)

## 1. Wunsch

- Ein neues Modul **Todo** im Stykker Hub: Listen, Aufgaben, Fälligkeit, Erinnerungen. Anlass: Microsoft stellt seine
  Todo-App ein (wann und in welchem Umfang, ist noch offen).
- Erinnerungen kommen als **Push aufs iPhone**, auch wenn die Web-App nicht offen ist.
- Das Modul läuft auf dem **Server-PC, der immer an ist** (welcher, steht außerhalb des Repos in `Docs`), nicht auf
  einem Arbeitsplatz-PC: ist der Hub aus, kommt kein Push.

## 2. Was Push auf dem iPhone braucht

Seit iOS 16.4 bekommt eine Web-App Push, auch geschlossen. Von Apple braucht es nichts (kein Entwicklerkonto, kein
Zertifikat, keine Gebühr); die VAPID-Schlüssel erzeugt der Hub selbst.

- Die Web-App ist über Safari mit „Zum Home-Bildschirm“ installiert (im Safari-Tab gibt es keinen Push).
- Die Seite läuft über **HTTPS**.
- Der Benutzer erlaubt Benachrichtigungen nach einem Tipp (Knopf „Benachrichtigungen an“).
- Ein **Service Worker** empfängt den Push und zeigt die Benachrichtigung.
- Der Server schickt den Push verschlüsselt (RFC 8291) und signiert (VAPID, ES256) an den Push-Dienst von Apple; dafür
  braucht er Internet nach außen.
- Jeder Push muss eine sichtbare Benachrichtigung zeigen (kein stiller Push). Ein Zähler am Symbol (Badge) geht.

## 3. Was fehlt

| # | Teil | Was zu tun ist |
|---|---|---|
| 1 | Prüfung hinter `tailscale serve` | `tailscale serve` verbindet sich von `127.0.0.1`; die Zentrale hält das für „dieser PC“ (Admin). Vor HTTPS muss die Zentrale weitergeleitete Anfragen wie ein Gerät im Netz prüfen (wie MeshShare mit `NetworkAccess`). **Zuerst.** |
| 2 | HTTPS für die Zentrale | `tailscale serve` auf 17400 (wie MeshShare auf 17444), Name in `hostNames`. |
| 3 | Service Worker | Neben dem vorhandenen Manifest: Push empfangen, Benachrichtigung zeigen, Klick öffnet die Aufgabe; später Offline-Ansicht. |
| 4 | Push senden | Verschlüsselung und VAPID mit den Bordmitteln von .NET (ECDH P-256, HKDF, AES-GCM, ECDSA) – kein neues Paket. Ein Paket (z. B. `WebPush`) nur mit OK des Besitzers. |
| 5 | Anmeldungen | Die Push-Anmeldung je gekoppeltem Gerät speichern; beim Entfernen des Geräts mit löschen. |
| 6 | Modul Todo | Listen, Aufgaben, Fälligkeit, Erinnerung; Datenordner wie jedes Modul; Planer im Hub, der fällige Erinnerungen schickt. Rolle je Modul wie gehabt (Viewer liest, Admin ändert). |
| 7 | Import (optional) | Aufgaben aus Microsoft To Do übernehmen (Export oder Microsoft Graph), solange es das gibt. |

## 4. Grenzen und offene Fragen

- **Nur ein Sender:** Laufen die Daten über MeshShare auch auf andere PCs, schickt nur der Server-PC Pushes – sonst
  kommen sie doppelt.
- **Offline ändern** am Handy und später abgleichen ist ein eigener, größerer Schritt.
- Läuft auf dem Server-PC der ganze Hub oder nur das Todo-Modul (`--modules todo`)?
- Welche Funktionen von Microsoft To Do braucht es wirklich (Wiederholungen, Unteraufgaben, geteilte Listen, „Mein Tag“)?

## 5. Schritte

1. T0: Prüfung hinter `tailscale serve` (Punkt 1), mit Tests.
2. T1: HTTPS für die Zentrale auf dem Server-PC, Web-App am iPhone installiert.
3. T2: Service Worker und Push-Sender; ein Testknopf „Push senden“ in der Zentrale.
4. T3: Modul Todo mit Erinnerungen.
5. T4 (optional): Import aus Microsoft To Do.
