// Die Hülle der Zentrale: Leiste, Übersicht und der Frame mit dem gewählten Modul.
// Die Module kommen aus /api/hub (stykker.json oder die Vorgabe); gewählt wird über #<id> in der Adresse.
(function () {
  "use strict";
  var root = document.documentElement;
  var nav = document.getElementById("nav");
  var frame = document.getElementById("frame");
  var overview = document.getElementById("overview");
  var down = document.getElementById("down");   // statt des Frames, wenn das gewählte Modul nicht antwortet
  var modules = [];
  var tileOf = {};   // Kacheln der Module im Prozess, nach Id
  var shown = null;   // Adresse, die der Frame gerade zeigt: ein Statusabruf lädt das Modul nicht neu
  var lastAccess = null;   // der letzte Stand von /api/hub/access (für die Wahl der Adresse des QR-Codes)
  var qrKey = "", qrRound = 0, devicesKey = "", waitingKey = "";
  var devicesPage = document.getElementById("devices-page");
  var DEVICES = "devices";   // die eigene Seite „Devices“ (#devices): kein Modul, sie gehört zur Zentrale

  // Zeichen der Module und der Leiste (24 × 24, Strich in der Schriftfarbe). Feste Zeichenketten, nichts von außen.
  var ICONS = {
    hub: '<rect x="4" y="4" width="7" height="7" rx="1.5"/><rect x="13" y="4" width="7" height="7" rx="1.5"/><rect x="4" y="13" width="7" height="7" rx="1.5"/><rect x="13" y="13" width="7" height="7" rx="1.5"/>',
    monitor: '<path d="M3 12h4l2.5-7 5 14L17 12h4"/>',
    sys: '<rect x="7" y="7" width="10" height="10" rx="2"/><path d="M10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4"/>',
    display: '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M12 16v4M8 20h8"/>',
    scan: '<path d="M4 8V6a2 2 0 0 1 2-2h2M16 4h2a2 2 0 0 1 2 2v2M20 16v2a2 2 0 0 1-2 2h-2M8 20H6a2 2 0 0 1-2-2v-2M3 12h18"/>',
    meshshare: '<circle cx="6" cy="12" r="2.6"/><circle cx="17.5" cy="6" r="2.6"/><circle cx="17.5" cy="18" r="2.6"/><path d="M8.3 10.8l6.9-3.6M8.3 13.2l6.9 3.6"/>',
    llm: '<path d="M11 4l1.7 4.8L17.5 10.5l-4.8 1.7L11 17l-1.7-4.8L4.5 10.5l4.8-1.7z"/><path d="M18.5 15v5M16 17.5h5"/>',
    starter: '<path d="M7 5.2v13.6a.8.8 0 0 0 1.2.7l11-6.8a.8.8 0 0 0 0-1.4l-11-6.8a.8.8 0 0 0-1.2.7z"/>',
    home: '<path d="M4 11l8-7 8 7M6 9.5V20h12V9.5M10 20v-5.5h4V20"/>',
    ext: '<circle cx="12" cy="12" r="8.5"/><path d="M3.5 12h17M12 3.5c5 5.5 5 11.5 0 17M12 3.5c-5 5.5-5 11.5 0 17"/>',
    devices: '<rect x="3" y="5" width="12" height="10" rx="1.5"/><path d="M6 19h6"/><rect x="16" y="9" width="5" height="10" rx="1.2"/>',
    theme: '<circle cx="12" cy="12" r="8.5"/><path d="M12 3.5a8.5 8.5 0 0 1 0 17z" fill="currentColor"/>',
    out: '<path d="M14 4h6v6M20 4l-9 9M18 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4"/>'
  };
  // Die Farbe je Modul: aus seinen Angaben (/api/hub/modules); ein fremder Dienst hat keine eigene
  var COLORS = { monitor: "--m-hud", home: "--m-home" };
  function icon(name) {
    var svg = '<svg viewBox="0 0 24 24" aria-hidden="true">' + (ICONS[name] || ICONS.ext) + "</svg>";
    return document.createRange().createContextualFragment(svg);
  }
  function iconBox(name, cls) { var box = el("span", { class: cls || "ico" }); box.append(icon(name)); return box; }
  function colorOf(m) { return "var(" + ((tileOf[m.id] || {}).color || COLORS[m.id] || (m.external ? "--m-ext" : "--acc")) + ")"; }
  document.querySelectorAll("[data-icon]").forEach(function (n) { n.append(icon(n.dataset.icon)); });

  function el(tag, attrs, text) {
    var node = document.createElement(tag);
    for (var name in attrs || {}) node.setAttribute(name, attrs[name]);
    if (text != null) node.textContent = text;
    return node;
  }

  function selected() {
    var id = location.hash.replace("#", "");
    if (id === DEVICES) return id;
    return modules.some(function (m) { return m.id === id; }) ? id : "";
  }

  // Das Fenster StykkerHub zeichnet ohne Grafikkarte (?shell=1), die Spiele der MiniApps ruckeln darin. Dort öffnet sie
  // deshalb Edge ("window:edge <Adresse>" an StykkerHub.UI). Im Browser, am Handy und mit --gpu bleiben sie im Frame.
  var params = new URLSearchParams(location.search);
  var noGpuWindow = params.has("window") && params.has("shell")
    && !!window.external && typeof window.external.sendMessage === "function";
  function opensInEdge(m) {
    if (!noGpuWindow || !m || !m.external) return false;
    try { return m.id === "miniapps" || /^\/miniapps(\/|$)/i.test(new URL(m.url, location.href).pathname); }
    catch (e) { return false; }
  }
  function openInEdge(m) { window.external.sendMessage("window:edge " + m.url); }

  // Eigene Module zeigen sich im Frame ohne eigene Marke und im Thema der Zentrale; ein fremder Dienst bleibt, wie er ist.
  function frameAddress(module) {
    if (module.external) return module.url;
    var url = new URL(module.url, location.href);
    url.searchParams.set("embed", "1");
    url.searchParams.set("theme", root.dataset.theme || "dark");
    return url.toString();
  }

  function drawNav() {
    var id = selected();
    nav.replaceChildren();
    var hub = el("button", { type: "button", "data-id": "" });
    hub.append(iconBox("hub"), el("span", { class: "t" }, "Hub"));
    if (!id) hub.setAttribute("aria-current", "page");
    nav.append(hub, el("span", { class: "sep" }));
    var externalStarted = false;
    modules.forEach(function (m) {
      // Der Monitor steht nicht in der Leiste (erreichbar über die Live-Werte der Übersicht), außer er ist gerade offen
      if (m.id === "monitor" && id !== "monitor") return;
      if (m.hasPage === false) return;   // ohne eigene Seite (Starter): nur die Kachel
      if (m.external && !externalStarted) { nav.append(el("span", { class: "sep" })); externalStarted = true; }
      var trouble = m.up ? troubleOf(m) : "bad";
      var button = el("button", { type: "button", "data-id": m.id, class: "mod" + (m.up ? " up" : " off") });
      button.style.setProperty("--m", colorOf(m));
      var box = iconBox(m.id in ICONS ? m.id : "ext");
      if (trouble) box.append(el("i", { class: "flag " + trouble }));   // nur, wenn etwas ist: grüne Punkte überall sagten nichts
      button.append(box, el("span", { class: "t" }, m.name));
      button.title = !m.up ? m.name + " does not answer" : trouble ? m.name + ": " + tileOf[m.id].tile.headline : opensInEdge(m) ? m.name + " (opens in Edge)" : m.kind === "link" ? m.name + " (opens in a new tab)" : m.name;
      if (m.id === id) button.setAttribute("aria-current", "page");
      nav.append(button);
    });
    // Das offene Modul ins Bild holen (am Handy passt nicht jede Schaltfläche in die Zeile)
    var current = nav.querySelector('[aria-current="page"]');
    if (current && nav.scrollWidth > nav.clientWidth) {
      var left = current.offsetLeft - nav.offsetLeft, right = left + current.offsetWidth;
      if (left < nav.scrollLeft || right > nav.scrollLeft + nav.clientWidth) nav.scrollLeft = left - (nav.clientWidth - current.offsetWidth) / 2;
    }
    // Ausblenden am Rand, solange die Zeile seitlich weitergeht: components/edges.js (nav hat data-edges)
    if (window.Stykker && window.Stykker.edges) window.Stykker.edges();
    var devicesButton = document.getElementById("devices-open");
    if (id === DEVICES) devicesButton.setAttribute("aria-current", "page"); else devicesButton.removeAttribute("aria-current");
  }
  // "warn" oder "bad", wenn das Modul etwas meldet, sonst ""
  function troubleOf(m) {
    var tile = (tileOf[m.id] || {}).tile;
    return tile && tile.state !== "ok" ? tile.state : "";
  }

  // Kopf einer Kachel: Zeichen in der Farbe des Moduls, Name (öffnet das Modul; seine Fläche ist die ganze Kachel),
  // darunter wozu es da ist, rechts der Zustand und „in neuem Tab“.
  function tileHead(m, what, state, canOpen) {
    var top = el("div", { class: "tile-top" });
    var text = el("div", { class: "tile-name" });
    var title = el("h2");
    if (canOpen) title.append(el("button", { type: "button", class: "open", "data-id": m.id }, m.name)); else title.textContent = m.name;
    text.append(title);
    if (what) text.append(el("div", { class: "muted what", title: what }, what));
    top.append(iconBox(m.id in ICONS ? m.id : "ext", "sign"), text);
    if (state) {
      var pill = el("span", { class: "state " + state[0] });
      pill.append(el("i"), document.createTextNode(state[1]));
      top.append(pill);
    }
    if (canOpen) {
      var where = opensInEdge(m) ? " in Edge" : " in a new tab";
      var tab = el("a", { class: "tab", href: m.url, target: "_blank", rel: "noopener", title: "Open " + m.name + where, "aria-label": "Open " + m.name + where });
      if (opensInEdge(m)) tab.addEventListener("click", function (e) { e.preventDefault(); openInEdge(m); });
      tab.append(icon("out"));
      top.append(tab);
    }
    return top;
  }

  // Kachel eines Moduls im Prozess (docs/plan-hub-module.md, 3.4): kein Laufzustand, nur ein Hinweis, wenn etwas nicht
  // stimmt; Überschrift, Zeilen, Werte und Schalter aus /api/hub/modules.
  function moduleTile(m) {
    var data = tileOf[m.id] || {};
    var t = data.tile || { state: "ok", headline: "" };
    // Ob es eine Seite gibt, sagt schon /api/hub: die Kachel ließe sich sonst beim Starter öffnen, bis ihre Daten da sind
    var hasPage = m.hasPage !== false && data.hasPage !== false;
    var tile = el("article", { class: "tile mod-tile " + t.state + (hasPage ? " can-open" : "") });
    tile.style.setProperty("--m", colorOf(m));
    tile.append(tileHead(m, data.what, t.state === "ok" ? null : [t.state, t.state === "bad" ? "Problem" : "Note"], hasPage));
    if (t.headline) tile.append(el("div", { class: "headline" }, t.headline));
    (t.lines || []).forEach(function (line) { tile.append(el("div", { class: "muted line" }, line)); });
    // Prozessor, Grafik und Speicher stehen schon groß in den Live-Werten darüber
    if (t.metrics && t.metrics.length && !(m.id === "sys" && pulseShown())) {
      var metrics = el("div", { class: "metrics" });
      t.metrics.forEach(function (x) {
        var box = el("div", { class: "metric" });
        box.append(el("div", { class: "v mono" }, x.value), el("div", { class: "k" }, x.label));
        if (typeof x.fill === "number") {
          var track = el("div", { class: "track" }), bar = el("i");
          bar.style.width = Math.max(0, Math.min(100, x.fill)) + "%";
          track.append(bar);
          box.append(track);
        }
        metrics.append(box);
      });
      tile.append(metrics);
    }
    if (t.actions && t.actions.length) {
      var actions = el("div", { class: "actions" });
      t.actions.forEach(function (a) {
        var button = el("button", { type: "button", class: a.kind === "toggle" ? "toggle" : "btn" });
        if (a.kind === "toggle") {
          button.setAttribute("aria-pressed", a.on ? "true" : "false");
          button.append(el("span", { class: "sw" }), document.createTextNode(a.label));
        } else button.textContent = a.label;
        button.disabled = !a.enabled;
        button.addEventListener("click", function () { runAction(m.id, a.id, button); });
        actions.append(button);
      });
      tile.append(actions);
    }
    var note = el("div", { class: "muted action-note", "aria-live": "polite" }, actionNotes[m.id] || "");
    note.id = "note-" + m.id;
    tile.append(note);
    return tile;
  }

  // Die Antwort auf eine fehlgeschlagene Aktion je Kachel: bleibt bis zur nächsten Aktion stehen (vorher nahm das
  // Neuzeichnen alle 5 s sie wieder weg)
  var actionNotes = {};

  function runAction(id, action, button) {
    button.disabled = true;
    delete actionNotes[id];
    function fail(message) {
      actionNotes[id] = message;
      var note = document.getElementById("note-" + id);
      if (note) note.textContent = message;
      button.disabled = false;
    }
    fetch("/api/hub/modules/" + encodeURIComponent(id) + "/actions/" + encodeURIComponent(action), { method: "POST" })
      .then(function (r) { return r.json().catch(function () { return { ok: false }; }); })
      .then(function (answer) {
        if (!answer.ok) { fail(answer.message || "That did not work."); return; }
        if (answer.tile && tileOf[id]) tileOf[id].tile = answer.tile;
        delete drawn[id];   // neu bauen, auch wenn sich nichts geändert hat: der Knopf ist sonst noch gesperrt
        drawTiles();
        setTimeout(loadTiles, 1500);
      })
      // Ohne Antwort (Zentrale weg, Netz weg) bliebe der Knopf sonst für immer gesperrt
      .catch(function () { fail("The hub did not answer. Try again."); });
  }

  function loadTiles() {
    return fetch("/api/hub/modules", { cache: "no-store" })
      .then(function (r) { return r.json(); })
      .then(function (data) {
        tileOf = {};
        (data.modules || []).forEach(function (x) { tileOf[x.id] = x; });
        if (!overview.hidden) drawTiles();
        if (!firstLoad) drawNav();
      })
      .catch(function () { });
  }

  // Ein eigenes Werkzeug auf seinem Port oder ein fremder Dienst: läuft er, und wo
  function serviceTile(m) {
    var tile = el("article", { class: "tile " + (m.up ? "up can-open" : "down") });
    tile.style.setProperty("--m", colorOf(m));
    var where = m.url.replace(/^https?:\/\//, "").replace(/\/$/, "");
    tile.append(tileHead(m, where, m.up ? ["good", "Running"] : ["", "Not running"], m.up));
    if (!m.up) tile.append(el("div", { class: "muted" }, "Start " + m.name + " and it appears here."));
    return tile;
  }

  // Kacheln stehen bleiben lassen, solange sich an ihnen nichts ändert: Fokus, Mauszeiger und Übergänge überleben so den
  // Abruf alle 5 s. drawn: Id -> { key, node }.
  var drawn = {};
  function tileNode(m) {
    var key = JSON.stringify([m, tileOf[m.id], actionNotes[m.id], m.id === "sys" && pulseShown()]);
    if (!drawn[m.id] || drawn[m.id].key !== key) drawn[m.id] = { key: key, node: m.inProcess ? moduleTile(m) : serviceTile(m) };
    return drawn[m.id].node;
  }
  function drawGroup(host, id, label, list) {
    var section = document.getElementById(id);
    if (!list.length) { if (section) section.remove(); return; }
    if (!section) {
      section = el("section", { id: id });
      section.append(el("div", { class: "group" }, label), el("div", { class: "tiles" }));
      host.append(section);
    }
    var grid = section.lastElementChild;
    var nodes = list.map(tileNode);
    // Reihen ohne Loch: drei je Reihe; bleiben zwei übrig, teilen sie sich die letzte, bleibt eine übrig, die letzten vier
    var rest = nodes.length % 3, wide = nodes.length < 3 ? nodes.length : rest === 2 ? 2 : rest === 1 ? 4 : 0;
    nodes.forEach(function (node, i) {
      node.classList.toggle("half", nodes.length > 1 && i >= nodes.length - wide);
      if (grid.children[i] === node) return;
      // Der Tastaturfokus bleibt auf derselben Kachel und demselben Knopf, auch wenn sie neu gebaut wurde
      var old = grid.children[i], place = old && focusPlace(old);
      if (old) old.replaceWith(node); else grid.append(node);
      if (place != null) restoreFocus(node, place);
    });
    while (grid.children.length > nodes.length) grid.lastElementChild.remove();
  }

  function drawTiles() {
    var tiles = document.getElementById("tiles");
    // Zwei Gruppen: die Stykker-Werkzeuge (Module im Prozess und eigene auf ihrem Port), dann die Dienste. Der Monitor
    // ist die Zentrale selbst und hat keine Kachel; seine Werte stehen darüber (docs/plan-hub-module.md).
    var tools = modules.filter(function (m) { return !m.external && m.id !== "monitor"; });
    var services = modules.filter(function (m) { return m.external; });
    drawGroup(tiles, "group-tools", "Stykker tools", tools);
    drawGroup(tiles, "group-services", "Services", services);
    var ordered = tools.concat(services);

    var none = document.getElementById("no-tiles");
    if (none) none.remove();
    if (!ordered.length) tiles.append(el("p", { class: "muted empty", id: "no-tiles" }, "No module is loaded in this hub."));

    // Der Satz neben der Überschrift: was nicht stimmt, beim Namen genannt; sonst, dass alles läuft
    var down = ordered.filter(function (m) { return !m.up; });
    var noted = ordered.filter(function (m) { return m.up && troubleOf(m); });
    var names = function (list) { return list.map(function (m) { return m.name; }).join(", "); };
    var bad = down.length || noted.some(function (m) { return troubleOf(m) === "bad"; });
    var parts = [];
    if (down.length) parts.push(names(down) + " not running");
    if (noted.length) parts.push("Look at " + names(noted));
    var health = document.getElementById("health");
    health.hidden = !ordered.length;
    health.className = "health " + (bad ? "bad" : parts.length ? "warn" : "good");
    health.lastElementChild.textContent = parts.length ? parts.join(" · ") : "Everything is running";
    document.getElementById("summary").textContent = "";
  }

  var focusable = "button, a[href], input, select, summary";
  function focusPlace(host) {
    var active = document.activeElement;
    return active && host.contains(active) ? Array.prototype.indexOf.call(host.querySelectorAll(focusable), active) : null;
  }
  function restoreFocus(host, place) {
    var item = host.querySelectorAll(focusable)[place];
    if (item && !item.disabled) item.focus({ preventScroll: true });
  }

  // ── Dieser PC, live: Prozessor, Grafik, Speicher und Durchsatz aus /api/snapshot (dieselbe Messung wie im Monitor).
  // Gefragt wird nur, solange die Übersicht zu sehen ist; ohne Antwort verschwindet der Streifen wieder. ──
  var pulse = document.getElementById("pulse");
  function pulseShown() { return !pulse.hidden; }
  function given(v) { return typeof v === "number" && isFinite(v) && v >= 0; }
  function setText(id, value) { var n = document.getElementById(id); if (n.textContent !== value) n.textContent = value; }
  function speed(bps) {
    if (!given(bps)) return "–";
    return bps >= 1048576 ? (bps / 1048576).toFixed(1) + " MB/s" : Math.round(bps / 1024) + " KB/s";
  }
  // Der neueste Wert steht rechts. Die Breite zeigt mindestens eine Minute: zwei Messwerte sind noch keine Kurve.
  function curve(svg, values) {
    var span = Math.max(60, values.length) - 1, d = "", first = null;
    values.forEach(function (v, i) {
      if (!given(v)) return;
      var x = 100 - ((values.length - 1 - i) / span) * 100, y = 39 - Math.min(100, v) * 0.37;
      if (first === null) first = x;
      d += (d ? " L" : "M") + x.toFixed(2) + " " + y.toFixed(2);
    });
    var paths = svg.children;
    paths[0].setAttribute("d", d ? d + " L100 40 L" + first.toFixed(2) + " 40 Z" : "");
    paths[1].setAttribute("d", d);
    paths[2].setAttribute("d", d);
  }
  function drawPulse(s) {
    var sys = s.system || {}, gpu = s.gpu || {}, io = s.io || {}, history = s.history || [];
    var percent = function (v) { return given(v) ? String(Math.round(v)) : "–"; };
    var ram = sys.ramTotalGb > 0 ? 100 * sys.ramUsedGb / sys.ramTotalGb : -1;
    setText("p-cpu", percent(sys.cpuPercent));
    setText("p-gpu", percent(gpu.utilPercent));
    setText("p-ram", percent(ram));
    setText("p-cpu-sub", s.cores ? s.cores + " cores" : "");
    setText("p-gpu-sub", given(gpu.vramUsedGb) && gpu.vramTotalGb > 0
      ? gpu.vramUsedGb.toFixed(1) + " / " + gpu.vramTotalGb.toFixed(0) + " GB" + (given(gpu.tempC) ? " · " + Math.round(gpu.tempC) + " °C" : "") : "");
    setText("p-ram-sub", sys.ramTotalGb > 0 ? sys.ramUsedGb.toFixed(1) + " / " + sys.ramTotalGb.toFixed(0) + " GB" : "");
    setText("p-net-rx", "↓ " + speed(io.netRxBps));
    setText("p-net-tx", "↑ " + speed(io.netTxBps));
    setText("p-disk-r", "↓ " + speed(io.diskReadBps));
    setText("p-disk-w", "↑ " + speed(io.diskWriteBps));
    var curves = pulse.querySelectorAll(".curve");
    ["cpu", "gpu", "ram"].forEach(function (key, i) { curves[i].parentNode.classList.toggle("hot", key !== "gpu" && Number(document.getElementById("p-" + key).textContent) >= 92);
      curve(curves[i], history.map(function (h) { return h[key]; })); });
  }
  function loadPulse() {
    return fetch("/api/snapshot", { cache: "no-store" })
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (s) { drawPulse(s); setPulse(true); })
      .catch(function () { setPulse(false); });
  }
  function setPulse(on) {
    if (pulse.hidden === !on) return;
    pulse.hidden = !on;
    if (!overview.hidden && modules.length) drawTiles();   // die Kachel von SYS zeigt ihre Werte nur ohne den Streifen
  }

  function show() {
    var id = selected();
    // Eine gemerkte Adresse (#miniapps) lädt im Fenster nicht doch den Frame: dann die Übersicht
    if (id && opensInEdge(modules.filter(function (m) { return m.id === id && m.up; })[0])) {
      history.replaceState(null, "", location.pathname + location.search);
      id = "";
    }
    var module = modules.filter(function (m) { return m.id === id; })[0];
    // Ein Dienst, der nicht antwortet, kommt nicht in den Frame (dort stünde nur die Fehlerseite des Browsers), sondern
    // ein Hinweis mit "Try again". Sobald er antwortet (Abruf alle 15 s), erscheint er von selbst.
    var unavailable = !!module && !module.up;
    overview.hidden = !!id;
    devicesPage.hidden = id !== DEVICES;
    frame.hidden = !module || unavailable;
    down.hidden = !unavailable;
    if (unavailable) {
      document.getElementById("down-title").textContent = module.name + " does not answer";
      document.getElementById("down-text").textContent = module.external
        ? "Start " + module.name + " and it appears here. The hub looks again every 15 seconds."
        : module.name + " is not running. The hub looks again every 15 seconds.";
    }
    var address = module && !unavailable ? frameAddress(module) : null;
    if (address !== shown) {
      shown = address;
      document.getElementById("loading").hidden = !address;
      // replace statt src: der Frame legt sonst eigene Schritte in den Verlauf, und die Zurück-Taste (am Handy die Geste)
      // blättert erst im Frame, während die Leiste stehen bleibt
      frame.dataset.address = address || "";
      frame.contentWindow.location.replace(address || "about:blank");
    }
    document.title = module ? module.name + " – Stykker Hub" : id === DEVICES ? "Devices – Stykker Hub" : "Stykker Hub";
    drawNav();
    if (!id) drawTiles();
  }

  // Antwortet die Zentrale nicht, bleibt der letzte Stand stehen; die Leiste sagt es, und es wird öfter nachgefragt.
  var offline = false, firstLoad = true;
  function setOffline(on) {
    offline = on;
    document.getElementById("offline").hidden = !on;
    // Noch nie geladen: statt einer leeren Seite die Übersicht mit dem Hinweis
    if (on && !modules.length && !shown) {
      overview.hidden = selected() === DEVICES;
      document.getElementById("summary").textContent = "The hub does not answer. Trying again …";
    }
  }
  // Der laufende Stand. Der erste gilt für diese Seite; meldet die Zentrale später einen anderen, ist die Seite veraltet.
  var pageBuild = null;
  function drawBuild(build) {
    if (!build) return;
    if (pageBuild === null) pageBuild = build.text;
    var label = document.getElementById("build"), stale = build.text !== pageBuild;
    label.textContent = build.label;
    label.title = build.tip;
    label.hidden = stale;
    document.getElementById("build-new").hidden = !stale;
    document.getElementById("build-foot").textContent = "StykkerHub " + build.text;
    document.getElementById("build-foot").title = build.tip;
  }
  document.getElementById("build-new").addEventListener("click", function () { location.reload(); });
  function load() {
    // Kacheln gleich mit anfragen; beim ersten Mal erst zeichnen, wenn beide da sind (sonst stehen kurz leere Kacheln da)
    var tiles = loadTiles();
    if (!selected()) loadPulse();
    return fetch("/api/hub", { cache: "no-store" })
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (data) { return firstLoad ? tiles.then(function () { return data; }) : data; })
      .then(function (data) {
        firstLoad = false;
        modules = data.modules || [];
        setOffline(false);
        drawBuild(data.build);
        show();
        return loadAccess();
      })
      .catch(function () { setOffline(true); });
  }

  // ── Geräte und Netz: nur an der Maschine selbst (die Antwort sagt, ob wir dort sind) ──
  function post(url, method) {
    var note = document.getElementById("devices-note");
    note.textContent = "";
    return fetch(url, { method: method || "POST", headers: { "Content-Type": "application/json" } })
      .then(function (r) { if (!r.ok) note.textContent = "The hub refused that (" + r.status + ")."; return loadAccess(); })
      .catch(function () { note.textContent = "The hub did not answer. Try again."; });
  }
  function when(iso) {
    if (!iso) return "never";
    var date = new Date(iso);
    return isNaN(date) ? "" : date.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
  }
  function roleSwitch(device, module) {
    var seg = el("span", { class: "seg" });
    ["viewer", "admin"].forEach(function (role) {
      var button = el("button", { type: "button", "data-role": role }, role);
      if (device.roles[module] === role) button.className = "on";
      button.setAttribute("aria-pressed", device.roles[module] === role ? "true" : "false");
      button.addEventListener("click", function () {
        post("/api/hub/devices/" + encodeURIComponent(device.id) + "/role?module=" + encodeURIComponent(module) + "&role=" + role);
      });
      seg.append(button);
    });
    return seg;
  }
  function drawAccess(access) {
    var section = document.getElementById("access");
    section.hidden = !access.local;
    document.getElementById("access-remote").hidden = !!access.local;
    document.getElementById("devices-open").hidden = !access.local;
    if (!access.local) return;
    lastAccess = access;
    document.getElementById("remote-state").textContent = access.remote ? "On: paired devices in your network" : "Off: only this PC";
    var toggle = document.getElementById("remote-toggle");
    toggle.textContent = access.remote ? "Turn off" : "Turn on";
    toggle.onclick = function () { post("/api/hub/remote?on=" + !access.remote); };
    document.getElementById("remote-note").textContent = access.remote !== access.listening
      ? "Restart the hub for this to take effect: the port is opened or closed at start."
      : access.remote ? "Open one of these on the device:" : "Nothing outside this PC can reach the hub.";
    var addresses = document.getElementById("addresses");
    addresses.replaceChildren();
    if (access.remote && access.listening) access.addresses.forEach(function (a) { addresses.append(el("span", null, a)); });

    document.getElementById("code").textContent = access.code;
    document.getElementById("code-off").hidden = access.remote;
    document.getElementById("code-left").textContent = Math.floor(access.expiresIn / 60) + ":" + String(access.expiresIn % 60).padStart(2, "0");
    document.getElementById("code-new").onclick = function () { post("/api/hub/code"); };
    drawQr(access);
    drawWaiting(access.requests || []);
    drawWaitingHint(access.requests || []);

    // Die Geräteliste wird nur neu aufgebaut, wenn sich etwas geändert hat: der Abruf kommt alle paar Sekunden
    // „Zuletzt gesehen“ ändert sich bei jedem Abruf eines Geräts: nur die Zellen auffrischen, nicht die Tabelle
    var devices = document.getElementById("devices");
    var key = JSON.stringify([access.devices.map(function (d) { return [d.id, d.name, d.address, d.roles]; }), access.modules]);
    if (key === devicesKey) {
      access.devices.forEach(function (d) {
        var cell = devices.querySelector('.device[data-id="' + CSS.escape(d.id) + '"] .when');
        if (cell) cell.textContent = when(d.lastSeen);
      });
      return;
    }
    devicesKey = key;
    // Nach dem Umschalten einer Rolle bleibt der Fokus auf derselben Stelle, und offene Geräte bleiben offen
    var active = document.activeElement, activeRow = active && devices.contains(active) ? active.closest(".device") : null;
    var place = activeRow ? { id: activeRow.dataset.id, item: focusPlace(activeRow) } : null;
    var open = {};
    devices.querySelectorAll(".device[open]").forEach(function (d) { open[d.dataset.id] = true; });
    devices.replaceChildren(el("span", { class: "label" }, "Paired devices" + (access.devices.length ? " · " + access.devices.length : "")));
    if (!access.devices.length) {
      devices.append(el("span", { class: "muted" }, "No device is paired yet. Turn on network access, open an address on the phone and type the code."));
      return;
    }
    // Je Gerät eine Zeile: Name, zuletzt gesehen und wo es Admin ist. Aufgeklappt die Rolle je Modul und „Remove“.
    // Die Module kommen aus der Konfiguration (Monitor, SYS, LLM und die übrigen aus stykker.json). Zuletzt gesehene zuerst.
    var columns = access.modules || [];
    var seen = function (d) { return Date.parse(d.lastSeen) || 0; };
    access.devices.slice().sort(function (a, b) { return seen(b) - seen(a); }).forEach(function (device) {
      var row = el("details", { class: "device", "data-id": device.id });
      row.open = !!open[device.id];
      var head = el("summary");
      var name = el("span", { class: "who" });
      name.append(el("b", null, device.name), el("small", { class: "mono" }, device.address || ""));
      var seenBox = el("span", { class: "seen muted" });
      seenBox.append(document.createTextNode("Last seen "), el("span", { class: "when" }, when(device.lastSeen)));
      var admin = columns.filter(function (c) { return device.roles[c.id] === "admin"; });
      var roles = el("span", { class: "roles" });
      if (!admin.length) roles.append(el("span", { class: "muted" }, "Viewer everywhere"));
      else if (admin.length === columns.length) roles.append(el("span", { class: "chip" }, "Admin everywhere"));
      else {
        roles.append(el("span", { class: "muted" }, "Admin of"));
        admin.forEach(function (c) { roles.append(el("span", { class: "chip" }, c.name)); });
      }
      head.append(name, seenBox, roles);
      var body = el("div", { class: "device-body" });
      var grid = el("div", { class: "role-grid" });
      columns.forEach(function (c) {
        var cell = el("div", { class: "role", role: "group", "aria-label": c.name });
        cell.append(el("span", null, c.name), roleSwitch(device, c.id));
        grid.append(cell);
      });
      var remove = el("button", { type: "button", class: "btn danger" }, "Remove this device");
      remove.addEventListener("click", function () {
        if (confirm("Remove " + device.name + "? It has to sign in with a new code to come back.")) post("/api/hub/devices/" + encodeURIComponent(device.id), "DELETE");
      });
      body.append(grid, remove);
      row.append(head, body);
      devices.append(row);
    });
    if (place && place.item !== null) {
      var again = devices.querySelector('.device[data-id="' + CSS.escape(place.id) + '"]');
      if (again) restoreFocus(again, place.item);
    }
  }
  // ── QR-Code: die Adresse wählt man aus der Liste (Vorgabe: die erste); neu geholt, wenn der Code wechselt ──
  function drawQr(access) {
    var box = document.getElementById("qr-box");
    var names = access.qrAddresses || [];
    var show = access.remote && access.listening && names.length > 0;
    box.hidden = !show;
    if (!show) return;
    var select = document.getElementById("qr-address");
    var list = names.join("|");
    if (select.dataset.list !== list) {
      select.dataset.list = list;
      select.replaceChildren();
      names.forEach(function (n) { select.append(el("option", { value: n }, n)); });
    }
    var key = select.value + "|" + access.code;
    if (key === qrKey) return;
    qrKey = key;
    qrRound += 1;
    document.getElementById("qr").src = "/api/hub/qr?address=" + encodeURIComponent(select.value) + "&r=" + qrRound;
  }
  document.getElementById("qr-address").addEventListener("change", function () { if (lastAccess) drawQr(lastAccess); });

  // ── Wartende Geräte: Name, Modul, Ziffern und Restzeit; „Deny“ je Anfrage ──
  function drawWaiting(requests) {
    var key = JSON.stringify(requests.map(function (r) { return [r.id, r.name, r.moduleName, r.code]; }));
    if (key === waitingKey) return;   // dieselbe Liste: nichts neu aufbauen, die Restzeit läuft in tickWaiting
    waitingKey = key;
    var list = document.getElementById("waiting-list");
    list.replaceChildren();
    if (!requests.length) {
      list.append(el("span", { class: "muted" }, "No device is waiting."));
      return;
    }
    requests.forEach(function (r) {
      var row = el("div", { class: "waiting-row" });
      var info = el("div", { class: "waiting-info" });
      var left = el("span", { class: "muted left" });
      left.dataset.end = String(Date.now() + r.expiresIn * 1000);
      info.append(el("b", null, r.name), document.createTextNode(" for " + r.moduleName + " · "),
        el("span", { class: "mono waiting-code" }, r.code), document.createTextNode(" · "), left);
      var deny = el("button", { type: "button", class: "btn" }, "Deny");
      deny.addEventListener("click", function () { post("/api/hub/requests/" + encodeURIComponent(r.id) + "/deny"); });
      row.append(info, deny);
      list.append(row);
    });
    tickWaiting();
  }
  // Die Zahl am Knopf „Devices“ und der Hinweis auf der Übersicht: das Handy wartet, bis hier jemand freigibt
  function drawWaitingHint(requests) {
    var count = document.getElementById("devices-count");
    count.hidden = !requests.length;
    count.textContent = requests.length ? String(requests.length) : "";
    count.title = requests.length ? "Devices waiting for approval" : "";
    document.getElementById("waiting-hint").hidden = !requests.length;
    if (requests.length) setText("waiting-hint-text", requests.length === 1 ? requests[0].name + " wants to connect" : requests.length + " devices want to connect");
  }
  function tickWaiting() {
    document.querySelectorAll("#waiting-list .left").forEach(function (node) {
      var left = Math.max(0, Math.floor((Number(node.dataset.end) - Date.now()) / 1000));
      node.textContent = Math.floor(left / 60) + ":" + String(left % 60).padStart(2, "0") + " left";
    });
  }

  // Die Ziffern in das Feld, Freigabe als Admin oder als Zuschauer. Die Ziffern gehen im Körper, nicht in der Adresse.
  function approve(role) {
    var input = document.getElementById("approve-code");
    var note = document.getElementById("approve-note");
    note.textContent = "";
    fetch("/api/hub/requests/approve", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ code: input.value, role: role }) })
      .then(function (r) { return r.json().then(function (answer) { return { ok: r.ok, answer: answer }; }); })
      .then(function (res) {
        if (res.ok) {
          input.value = "";
          note.textContent = res.answer.name + " is signed in as " + role + ".";
        } else {
          note.textContent = res.answer.message || "Could not approve.";
        }
        return loadAccess();
      })
      .catch(function () { note.textContent = "The hub did not answer. Try again."; });
  }
  document.getElementById("approve-admin").addEventListener("click", function () { approve("admin"); });
  document.getElementById("approve-viewer").addEventListener("click", function () { approve("viewer"); });

  function loadAccess() {
    return fetch("/api/hub/access", { cache: "no-store" })
      .then(function (r) { return r.json(); })
      .then(function (access) { drawAccess(access); if (access.local) loadServices(); })
      .catch(function () { });
  }

  // ── Fremde Dienste: eintragen, URL ersetzen, entfernen. Nur an der Maschine; die Antwort trägt nie ein Token. ──
  var servicesKey = "";
  function loadServices() {
    return fetch("/api/hub/services", { cache: "no-store" })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (data) { if (data) drawServices(data); })
      .catch(function () { });
  }
  function drawServices(data) {
    var portInput = document.getElementById("svc-port");
    if (!portInput.value && data.suggestedPort) portInput.value = data.suggestedPort;
    var key = JSON.stringify(data.services);
    if (key === servicesKey) return;   // dieselbe Liste: nichts neu aufbauen, eine offene Eingabe bleibt
    servicesKey = key;
    var list = document.getElementById("services-list");
    list.replaceChildren();
    if (!data.services.length) {
      list.append(el("span", { class: "muted" }, "No service yet. Add a page the hub shows, or a program it forwards."));
      return;
    }
    var table = el("table");
    var head = el("tr");
    ["Service", "Address", "State", ""].forEach(function (h) { head.append(el("th", null, h)); });
    var thead = el("thead");
    thead.append(head);
    var body = el("tbody");
    table.append(thead, body);
    data.services.forEach(function (s) {
      var row = el("tr");
      var name = el("td");
      var linkLike = s.kind === "link" || s.kind === "frame";
      name.append(el("b", null, s.name), el("small", { class: "mono" }, s.id + " · " + (linkLike ? s.kind : "port " + s.port)));
      var address = el("td", { "data-k": "Address" }, linkLike ? s.url : (s.target || "no address"));
      address.className = "mono";
      var state = el("td", { "data-k": "State" }, linkLike ? (s.kind === "link" ? "opens in a new tab" : "shown under the bar")
        : (s.tokenSet ? "token set" : "no token") + " · " + (s.running ? "forwarding" : "starts after a restart"));
      var actions = el("td");
      var replace = el("button", { type: "button", class: "btn" }, "Replace URL");
      var remove = el("button", { type: "button", class: "btn" }, "Remove");
      if (linkLike) actions.append(remove); else actions.append(replace, document.createTextNode(" "), remove);
      row.append(name, address, state, actions);
      body.append(row);

      var edit = el("tr", { class: "svc-edit", hidden: "" });
      var editCell = el("td", { colspan: "4" });
      var input = el("input", { class: "mono", "aria-label": "New Local Control URL", placeholder: "http://<address>:<port>/#token=…", autocomplete: "off" });
      var save = el("button", { type: "button", class: "btn" }, "Save");
      var cancel = el("button", { type: "button", class: "btn" }, "Cancel");
      editCell.append(input, document.createTextNode(" "), save, document.createTextNode(" "), cancel);
      edit.append(editCell);
      body.append(edit);
      replace.addEventListener("click", function () { edit.hidden = !edit.hidden; if (!edit.hidden) input.focus(); });
      cancel.addEventListener("click", function () { input.value = ""; edit.hidden = true; });
      save.addEventListener("click", function () {
        serviceCall("/api/hub/services/" + encodeURIComponent(s.id) + "/url", "POST", { url: input.value }, function () {
          input.value = ""; edit.hidden = true;
        });
      });
      remove.addEventListener("click", function () {
        if (!confirm(linkLike ? "Remove " + s.name + " from the hub?" : "Remove " + s.name + " from the hub? Its port closes at the next start of the hub.")) return;
        serviceCall("/api/hub/services/" + encodeURIComponent(s.id), "DELETE", null, load);
      });
    });
    list.append(table);
  }
  // Ein Aufruf an die Dienste: die Meldung der Zentrale steht unter der Liste. ok = was nach Erfolg geschieht.
  function serviceCall(url, method, body, ok) {
    var note = document.getElementById("svc-note");
    note.textContent = "";
    var init = { method: method, headers: {} };
    if (body) { init.headers["Content-Type"] = "application/json"; init.body = JSON.stringify(body); }
    return fetch(url, init)
      .then(function (r) { return r.json().then(function (answer) { return { ok: r.ok, answer: answer }; }); })
      .then(function (res) {
        note.textContent = res.answer.message || (res.ok ? "Done." : "Could not do that.");
        if (res.ok && ok) ok();
        servicesKey = "";   // die Liste neu holen, auch wenn sich ihre Anzeige nicht geändert hat
        return loadServices();
      })
      .catch(function () { note.textContent = "The hub did not answer. Try again."; });
  }
  document.getElementById("link-add").addEventListener("click", function () {
    var fields = ["link-name", "link-id", "link-url"].map(function (id) { return document.getElementById(id); });
    serviceCall("/api/hub/services/link", "POST", {
      name: fields[0].value, id: fields[1].value, url: fields[2].value, kind: document.getElementById("link-kind").value,
    }, function () { fields.forEach(function (f) { f.value = ""; }); load(); });
  });
  document.getElementById("svc-add").addEventListener("click", function () {
    var name = document.getElementById("svc-name");
    var id = document.getElementById("svc-id");
    var port = document.getElementById("svc-port");
    var url = document.getElementById("svc-url");
    serviceCall("/api/hub/services", "POST", { name: name.value, id: id.value, port: Number(port.value), url: url.value }, function () {
      name.value = ""; id.value = ""; port.value = ""; url.value = "";
    });
  });

  // ── Leiste ── Sie steht immer oben, auch am Handy und als App: von dort erreicht man jedes Modul.
  // Im Fenster StykkerHub (randlos, wie der Starter) ist sie zugleich die Titelleiste: ziehen verschiebt das Fenster,
  // Doppelklick maximiert, rechts –, □ und ✕. ✕ legt das Fenster ins Tray; der Hub läuft weiter.
  (function windowBar() {
    var shell = window.external && typeof window.external.sendMessage === "function";
    if (!shell || !new URLSearchParams(location.search).has("window")) return;
    root.classList.add("window");
    var send = function (m) { try { window.external.sendMessage(m); } catch (e) { } };
    var maximized = false;
    var tools = document.querySelector("#bar .tools");
    var buttons = el("span", { class: "winbtns" });
    var min = el("button", { type: "button", class: "wbtn", title: "Minimize", "aria-label": "Minimize" }, "–");
    var max = el("button", { type: "button", class: "wbtn", title: "Maximize", "aria-label": "Maximize" }, "□");
    var close = el("button", { type: "button", class: "wbtn close", title: "Close to the tray", "aria-label": "Close to the tray" }, "✕");
    function toggle() {
      maximized = !maximized;
      document.documentElement.classList.toggle("win-max", maximized);
      send(maximized ? "window:maximize" : "window:restore");
      max.textContent = maximized ? "❐" : "□";
      max.title = maximized ? "Restore" : "Maximize";
    }
    min.addEventListener("click", function () { send("window:minimize"); });
    max.addEventListener("click", toggle);
    close.addEventListener("click", function () { send("window:close"); });
    buttons.append(min, max, close);
    tools.append(buttons);

    var NO_DRAG = "button, input, select, label, a";
    // Ziehen: "window:drag" lässt Windows selbst verschieben (wie eine echte Titelleiste – auch auf andere Monitore,
    // mit anderer Skalierung und Andocken). Die Schritte per "window:move" bleiben für andere Systeme; Windows ignoriert sie.
    var drag = false, lastX = 0, lastY = 0;
    var bar = document.getElementById("bar");
    bar.addEventListener("mousedown", function (e) {
      if (e.button !== 0 || e.target.closest(NO_DRAG)) return;
      e.preventDefault();
      if (e.detail >= 2) { drag = false; toggle(); return; }   // Doppelklick: nach dem Windows-Ziehen kommt kein dblclick mehr
      drag = true; lastX = e.screenX; lastY = e.screenY;
      send("window:drag");
    });
    document.addEventListener("mousemove", function (e) {
      if (!drag) return;
      if (e.buttons === 0) { drag = false; return; }   // das Loslassen hat Windows beim Ziehen verschluckt
      var dx = e.screenX - lastX, dy = e.screenY - lastY;
      lastX = e.screenX; lastY = e.screenY;
      if (dx || dy) send("window:move " + dx + "," + dy);
    });
    document.addEventListener("mouseup", function () { drag = false; });

    // Ränder zum Vergrößern: randlose Fenster haben keinen Rahmen. Unsichtbare Zonen (6 px, Ecken 12 px) schicken
    // "window:resize <Rand>", Windows zieht dann selbst wie an einem echten Rahmen.
    (function () {
      var zones = { n: "top:0;left:12px;right:12px;height:6px;cursor:ns-resize", s: "bottom:0;left:12px;right:12px;height:6px;cursor:ns-resize",
        w: "left:0;top:12px;bottom:12px;width:6px;cursor:ew-resize", e: "right:0;top:12px;bottom:12px;width:6px;cursor:ew-resize",
        nw: "left:0;top:0;width:12px;height:12px;cursor:nwse-resize", ne: "right:0;top:0;width:12px;height:12px;cursor:nesw-resize",
        sw: "left:0;bottom:0;width:12px;height:12px;cursor:nesw-resize", se: "right:0;bottom:0;width:12px;height:12px;cursor:nwse-resize" };
      Object.keys(zones).forEach(function (edge) {
        var z = document.createElement("div");
        z.className = "win-resize";
        z.style.cssText = "position:fixed;z-index:2147483647;" + zones[edge];
        z.addEventListener("mousedown", function (e) {
          if (e.button !== 0 || document.documentElement.classList.contains("win-max")) return;
          e.preventDefault(); e.stopPropagation();
          send("window:resize " + edge);
        });
        document.body.appendChild(z);
      });
    })();
  })();

  document.addEventListener("click", function (e) {
    var button = e.target.closest("button[data-id]");
    if (!button) return;
    // Ein Dienst der Art "link" verbietet das Einbetten: er öffnet sich in einem neuen Tab, die Zentrale bleibt, wo sie ist
    var target = modules.filter(function (m) { return m.id === button.dataset.id; })[0];
    if (target && target.up && opensInEdge(target)) { openInEdge(target); return; }
    if (target && target.kind === "link") { window.open(target.url, "_blank", "noopener"); return; }
    location.hash = button.dataset.id;
    if (!button.dataset.id) history.replaceState(null, "", location.pathname + location.search);   // ?window und ?shell überstehen so ein Neuladen
    show();
  });
  window.addEventListener("hashchange", show);
  document.getElementById("down-retry").addEventListener("click", function () { load(); });

  frame.addEventListener("load", function () { document.getElementById("loading").hidden = true; });

  // ── Thema: dasselbe wie im Monitor, und das Modul im Frame folgt ──
  var themeButton = document.getElementById("theme");
  function drawTheme() {
    var other = root.dataset.theme === "titan" ? "Dark" : "Titan";
    document.getElementById("theme-name").textContent = other;
    themeButton.title = "Switch to the " + other + " theme";
    themeButton.setAttribute("aria-label", themeButton.title);
    // Die Statusleiste des Handys (installierte App) in der Farbe der Leiste, auch im hellen Thema
    var meta = document.querySelector('meta[name="theme-color"]');
    var top = getComputedStyle(root).getPropertyValue("--bg-top").trim();
    if (meta && top) meta.setAttribute("content", top);
  }
  themeButton.addEventListener("click", function () {
    root.dataset.theme = root.dataset.theme === "titan" ? "dark" : "titan";
    try { localStorage.setItem("stykkerhud.theme", root.dataset.theme); } catch (e) { }
    drawTheme();
    show();
  });
  drawTheme();

  // Nachfragen nur, solange die Seite zu sehen ist (wie der Monitor): ein Tab im Hintergrund kostet nichts. Ist die
  // Zentrale weg, alle 3 s statt alle 15 s; kommt die Seite wieder nach vorn, sofort.
  (function poll() {
    // Der nächste Abruf richtet sich nach dem Ergebnis dieses: erst danach wissen wir, ob die Zentrale da ist
    (document.hidden ? Promise.resolve() : load()).then(function () { setTimeout(poll, offline ? 3000 : 15000); });
  })();
  document.addEventListener("visibilitychange", function () { if (!document.hidden) load(); });
  setInterval(function () { if (!document.hidden && !offline && !overview.hidden) loadTiles(); }, 5000);
  // Die Live-Werte: gleich beim Öffnen der Übersicht und dann alle 2 s
  setInterval(function () { if (!document.hidden && !offline && !overview.hidden) loadPulse(); }, 2000);
  // Auf der Übersicht und unter „Devices“ am PC kommen Geräte und Wartende schneller: das Handy wartet auf die Freigabe
  setInterval(function () { if (!document.hidden && !offline && (!overview.hidden || !devicesPage.hidden) && !document.getElementById("access").hidden) loadAccess(); }, 3000);
  setInterval(tickWaiting, 1000);
})();
