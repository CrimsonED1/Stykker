// Wächter gegen eine eingefrorene Seite: der Server zeichnet das Layout alle 2 s neu und zählt dabei .page[data-beat] hoch.
// Bleibt der Zähler rund 10 s stehen, obwohl die Seite sichtbar ist, zeigt sie „Display is out of date“ und lädt sich neu.
//  - Neu geladen wird nur, wenn /api/ping antwortet (sonst stünde im Rahmen der Zentrale eine Fehlerseite des Browsers),
//    höchstens MAX_RELOADS Mal in RELOAD_WINDOW und nie über angefangene Eingaben, offene Dialoge oder ein Gespräch hinweg:
//    dann bleibt der Hinweis mit dem Knopf stehen.
//  - Läuft der Zähler, aber die Messung (data-tick) steht, hilft kein Neuladen: nur der Hinweis.
//  - Zeichnet der Browser keine Bilder mehr (requestAnimationFrame), wird einmal neu geladen; der Hinweis wäre nicht zu sehen.
// Der Grund und der letzte Fehler der Seite gehen an /api/pagelog ins Protokoll des Servers.
(function () {
    const CHECK = 1000, STALE = 10000, FIRST = 30000, OFFLINE = 25000, RETRY = 5000, GAP = 5000;
    const MAX_RELOADS = 3, RELOAD_WINDOW = 5 * 60000;
    const GUARD_KEY = 'stykker.reloads', PAINT_KEY = 'stykker.paintReload';
    const root = document.documentElement;

    // Letzter Fehler der Seite: Blazor meldet einen Abbruch nur auf der Konsole
    let lastError = '';
    const text = (x) => { try { return x && x.stack ? String(x.stack) : String(x); } catch (e) { return '?'; } };
    const conError = console.error;
    console.error = function () { lastError = Array.prototype.map.call(arguments, text).join(' '); conError.apply(console, arguments); };
    window.addEventListener('error', (e) => { lastError = text(e.error || e.message); });
    window.addEventListener('unhandledrejection', (e) => { lastError = text(e.reason); });

    // Eingaben, die beim Neuladen verloren gingen: angefasste Felder, die noch da und nicht leer sind
    const touched = new Set();
    document.addEventListener('input', (e) => { if (e.target) touched.add(e.target); }, true);
    function hasInput() {
        for (const el of touched) {
            if (!el.isConnected) { touched.delete(el); continue; }
            if (el.isContentEditable ? el.textContent : el.value) return true;
        }
        return !!document.querySelector('.modal, .chat .turn');
    }

    function reloads() {
        const now = Date.now();
        return JSON.parse(sessionStorage.getItem(GUARD_KEY) || '[]').filter((t) => now - t >= 0 && now - t < RELOAD_WINDOW);
    }
    // Ohne Sitzungsspeicher lässt sich nicht zählen, dann lädt die Seite nie von selbst
    function mayReload() { try { return reloads().length < MAX_RELOADS; } catch (e) { return false; } }
    function noteReload() { try { sessionStorage.setItem(GUARD_KEY, JSON.stringify(reloads().concat(Date.now()))); return true; } catch (e) { return false; } }

    async function reachable() {
        const stop = new AbortController(), t = setTimeout(() => stop.abort(), 3000);
        try { return (await fetch('/api/ping', { cache: 'no-store', signal: stop.signal })).ok; }
        catch (e) { return false; }
        finally { clearTimeout(t); }
    }
    async function report(reason, action) {
        const stop = new AbortController(), t = setTimeout(() => stop.abort(), 2000);
        try {
            await fetch('/api/pagelog', { method: 'POST', signal: stop.signal, body: reason + ', ' + action + ', page ' + location.pathname + (lastError ? ', last error: ' + lastError.slice(0, 1500) : '') });
        } catch (e) { /* Server weg: dann eben ohne Eintrag */ }
        finally { clearTimeout(t); }
    }

    // Hinweis: steht außerhalb von Blazor in App.razor, die Texte kommen von dort (data-*)
    function banner(kind) {
        const el = document.getElementById('stale-bar');
        if (!el) return;
        const msg = kind ? el.dataset[kind] || '' : '';
        if (el.hidden === !kind && el.firstElementChild.textContent === msg) return;
        el.firstElementChild.textContent = msg;
        el.querySelector('button').hidden = kind === 'engine';
        el.hidden = !kind;
    }

    let beat = null, beatAt = 0, live = false, tick = null, tickAt = 0, frameAt = 0, checkAt = 0, triedAt = 0;
    let reported = '', busy = false, broken = false;
    function reset(now) { beatAt = tickAt = frameAt = now; }

    async function recover(reason, now) {
        if (busy || now - triedAt < RETRY) return;
        busy = true;
        triedAt = now;
        try {
            const ok = await reachable();
            if (!ok) { banner('gone'); return; }
            const keep = hasInput(), go = !keep && mayReload();
            if (reason !== 'no new picture') banner(go ? 'reload' : keep ? 'input' : 'limit');
            const action = go ? 'reloading' : keep ? 'not reloading (input on the page)' : 'not reloading (limit reached)';
            if (reported !== reason + action) { reported = reason + action; await report(reason, action); }
            // zwischen Prüfung und Neuladen kann jemand tippen oder die Seite wieder laufen
            if (go && !hasInput() && (broken || reason === 'no new picture' || beatAt <= now) && noteReload()) location.reload();
        } finally { busy = false; }
    }

    function check() {
        const now = performance.now(), gap = now - checkAt > GAP;
        checkAt = now;
        const page = document.querySelector('.page[data-beat]');
        if (page) {
            if (page.dataset.beat !== beat) { live = beat !== null; beat = page.dataset.beat; beatAt = now; }
            if (page.dataset.tick !== tick) { tick = page.dataset.tick; tickAt = now; }
        }
        if (beat === null) return;                                              // Seite ohne Layout (Anmeldung)
        if (document.visibilityState !== 'visible' || gap) { reset(now); return; }   // verdeckt oder nach dem Standby: neu zählen
        const age = now - beatAt, off = root.classList.contains('conn-off');
        if (broken) { recover('page error', now); return; }
        if (off) { if (age > OFFLINE) recover('connection lost', now); return; }     // erst verbindet Blazor selbst neu
        if (age > (live ? STALE : FIRST)) { recover('no update', now); return; }
        banner(live && age < GAP && now - tickAt > STALE ? 'engine' : '');
        reported = '';
        paint(now);
    }

    // Bilder: die Daten kommen an, aber der Browser zeichnet nicht mehr. Nur einmal neu laden, bis wieder ein Bild kam.
    function frame() { frameAt = performance.now(); setTimeout(() => requestAnimationFrame(frame), CHECK); }
    let painted = false;
    function paint(now) {
        let tried = true;
        try {
            tried = sessionStorage.getItem(PAINT_KEY) === '1';
            if (now - frameAt < 3000) { if (painted && tried) sessionStorage.removeItem(PAINT_KEY); painted = true; return; }
            if (now - frameAt < STALE || tried || hasInput()) return;
            sessionStorage.setItem(PAINT_KEY, '1');
        } catch (e) { return; }
        recover('no new picture', now);
    }

    function start() {
        const err = document.getElementById('blazor-error-ui');
        if (err) new MutationObserver(() => { if (err.style.display === 'block') { broken = true; check(); } }).observe(err, { attributes: true, attributeFilter: ['style'] });
        const btn = document.querySelector('#stale-bar button');
        if (btn) btn.addEventListener('click', async () => { if (await reachable()) location.reload(); else banner('gone'); });
        reset(performance.now());
        checkAt = performance.now();
        requestAnimationFrame(frame);
        setInterval(check, CHECK);
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
    document.addEventListener('visibilitychange', () => reset(performance.now()));
})();
