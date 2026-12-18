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

  function el(tag, attrs, text) {
    var node = document.createElement(tag);
    for (var name in attrs || {}) node.setAttribute(name, attrs[name]);
    if (text != null) node.textContent = text;
    return node;
  }

  function selected() {
    var id = location.hash.replace("#", "");
    return modules.some(function (m) { return m.id === id; }) ? id : "";
  }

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
    var hub = el("button", { type: "button", "data-id": "" }, "Hub");
    if (!id) hub.setAttribute("aria-current", "page");
    nav.append(hub, el("span", { class: "sep" }));
    var externalStarted = false;
    modules.forEach(function (m) {
      // Der Monitor steht nicht in der Leiste (erreichbar über die Kachel von SYS), außer er ist gerade offen
      if (m.id === "monitor" && id !== "monitor") return;
      if (m.hasPage === false) return;   // ohne eigene Seite (Starter): nur die Kachel
      if (m.external && !externalStarted) { nav.append(el("span", { class: "sep" })); externalStarted = true; }
      var button = el("button", { type: "button", "data-id": m.id, class: "mod" + (m.up ? " up" : "") + (m.external ? " ext" : "") }, m.name);
      button.title = m.up ? m.url : m.name + " does not answer";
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
  }

  // Kachel eines Moduls im Prozess (docs/plan-hub-module.md, 3.4): kein Laufzustand, nur ein Hinweis, wenn etwas nicht
  // stimmt; Überschrift, Zeilen, Werte und Schalter aus /api/hub/modules.
  function moduleTile(m) {
    var data = tileOf[m.id] || {};
    var t = data.tile || { state: "ok", headline: "" };
    var tile = el("article", { class: "tile mod-tile " + t.state });
    if (data.color) tile.style.setProperty("--m", "var(" + data.color + ")");
    var top = el("div", { class: "tile-top" });
    top.append(el("h2", null, m.name.toUpperCase()));
    if (data.what) top.append(el("span", { class: "muted what", title: data.what }, data.what));   // gekürzt neben "Note": ganz im Titel
    if (t.state !== "ok") {
      var state = el("span", { class: "state " + t.state });
      state.append(el("i"), document.createTextNode(t.state === "bad" ? "Problem" : "Note"));
      top.append(state);
    }
    tile.append(top);
    if (t.headline) tile.append(el("div", { class: "headline" }, t.headline));
    (t.lines || []).forEach(function (line) { tile.append(el("div", { class: "muted line" }, line)); });
    if (t.metrics && t.metrics.length) {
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
    var foot = el("div", { class: "tile-foot" });
    foot.append(el("span", { class: "mono" }, m.kind === "service" ? "service" : "module"));
    // Ob es eine Seite gibt, sagt schon /api/hub: die Kachel zeigt sonst „Open“ beim Starter, bis ihre Daten da sind
    var hasPage = m.hasPage !== false && data.hasPage !== false;
    if (hasPage) foot.append(el("button", { type: "button", class: "btn", "data-id": m.id }, "Open"));
    // Der Monitor (die Seite der Zentrale mit den Verläufen) ist über SYS erreichbar, er hat keine eigene Kachel
    if (m.id === "sys" && modules.some(function (x) { return x.id === "monitor"; }))
      foot.append(el("button", { type: "button", class: "btn", "data-id": "monitor" }, "Monitor"));
    if (hasPage) foot.append(el("a", { class: "btn", href: m.url, target: "_blank", rel: "noopener" }, "New tab"));
    tile.append(foot);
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
      })
      .catch(function () { });
  }

  function drawTiles() {
    var tiles = document.getElementById("tiles");
    // Der Tastaturfokus bleibt beim Neuzeichnen auf derselben Kachel und demselben Knopf (vorher fiel er alle 5 s weg)
    var focus = focusPlace(tiles);
    tiles.replaceChildren();
    // Zwei Gruppen: die Stykker-Werkzeuge (Module im Prozess und eigene auf ihrem Port), dann die Dienste. Der Monitor
    // ist die Zentrale selbst und hat keine Kachel; SYS zeigt die Gesamtwerte (docs/plan-hub-module.md).
    var tools = modules.filter(function (m) { return !m.external && m.id !== "monitor"; });
    var services = modules.filter(function (m) { return m.external; });
    function group(label) { tiles.append(el("div", { class: "group label" }, label)); }
    if (tools.length) group("Stykker tools");
    var ordered = tools.concat(services);
    ordered.forEach(function (m, i) {
      if (i === tools.length && services.length) group("Services");
      if (m.inProcess) { tiles.append(moduleTile(m)); return; }
      var tile = el("article", { class: "tile " + (m.up ? "up" : "down") });
      var top = el("div", { class: "tile-top" });
      top.append(el("h2", null, m.name.toUpperCase()));
      if (m.external) top.append(el("span", { class: "muted" }, "external"));
      var state = el("span", { class: "state" });
      state.append(el("i"), document.createTextNode(m.up ? "Running" : "Not running"));
      top.append(state);
      var foot = el("div", { class: "tile-foot" });
      foot.append(el("span", { class: "mono" }, m.url.replace(/^https?:\/\//, "").replace(/\/$/, "")));
      var open = el("button", { type: "button", class: "btn", "data-id": m.id }, "Open");
      open.disabled = !m.up;
      foot.append(open);
      tile.append(top);
      if (!m.up) tile.append(el("div", { class: "muted" }, "Start " + m.name + " and it appears here."));
      tile.append(foot);
      tiles.append(tile);
    });
    // Der Monitor ist die Zentrale selbst: er zählt weder hier noch dort. Ein Dienst im Prozess (Starter) steht bei den
    // Diensten und zählt darum bei den anderen, nicht bei "in the hub".
    function insideHub(m) { return m.inProcess && m.kind !== "service"; }
    var inside = modules.filter(insideHub).length;
    var others = modules.filter(function (m) { return !insideHub(m) && m.id !== "monitor"; });
    var up = others.filter(function (m) { return m.up; }).length;
    var parts = [];
    if (inside) parts.push(inside + " in the hub");
    if (others.length) parts.push(up + " of " + others.length + " others running");
    document.getElementById("summary").textContent = parts.join(" · ");
    if (!ordered.length) tiles.append(el("p", { class: "muted empty" }, "No module is loaded in this hub."));
    restoreFocus(tiles, focus);
  }

  var focusable = "button, a[href], input, select";
  function focusPlace(host) {
    var active = document.activeElement;
    if (!active || !host.contains(active)) return null;
    var tile = active.closest("article");
    if (!tile) return null;
    return { tile: Array.prototype.indexOf.call(host.children, tile), item: Array.prototype.indexOf.call(tile.querySelectorAll(focusable), active) };
  }
  function restoreFocus(host, place) {
    if (!place) return;
    var tile = host.children[place.tile];
    var item = tile && tile.querySelectorAll(focusable)[place.item];
    if (item && !item.disabled) item.focus({ preventScroll: true });
  }

  function show() {
    var id = selected();
    var module = modules.filter(function (m) { return m.id === id; })[0];
    // Ein Dienst, der nicht antwortet, kommt nicht in den Frame (dort stünde nur die Fehlerseite des Browsers), sondern
    // ein Hinweis mit "Try again". Sobald er antwortet (Abruf alle 15 s), erscheint er von selbst.
    var unavailable = !!module && !module.up;
    overview.hidden = !!module;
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
      if (address) frame.src = address; else frame.removeAttribute("src");
    }
    document.title = module ? module.name + " – Stykker Hub" : "Stykker Hub";
    drawNav();
    if (!module) drawTiles();
  }

  // Antwortet die Zentrale nicht, bleibt der letzte Stand stehen; die Leiste sagt es, und es wird öfter nachgefragt.
  var offline = false, firstLoad = true;
  function setOffline(on) {
    offline = on;
    document.getElementById("offline").hidden = !on;
    // Noch nie geladen: statt einer leeren Seite die Übersicht mit dem Hinweis
    if (on && !modules.length && !frame.src) {
      overview.hidden = false;
      document.getElementById("summary").textContent = "The hub does not answer. Trying again …";
    }
  }
  function load() {
    // Kacheln gleich mit anfragen; beim ersten Mal erst zeichnen, wenn beide da sind (sonst stehen kurz leere Kacheln da)
    var tiles = loadTiles();
    return fetch("/api/hub", { cache: "no-store" })
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (data) { return firstLoad ? tiles.then(function () { return data; }) : data; })
      .then(function (data) {
        firstLoad = false;
        modules = data.modules || [];
        setOffline(false);
        show();
        return loadAccess();
      })
      .catch(function () { setOffline(true); });
  }

  // ── Geräte und Netz: nur an der Maschine selbst (die Antwort sagt, ob wir dort sind) ──
  function post(url, method) {
    return fetch(url, { method: method || "POST", headers: { "Content-Type": "application/json" } }).then(loadAccess);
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

    // Die Geräteliste wird nur neu aufgebaut, wenn sich etwas geändert hat: der Abruf kommt alle paar Sekunden
    // „Zuletzt gesehen“ ändert sich bei jedem Abruf eines Geräts: nur die Zellen auffrischen, nicht die Tabelle
    var devices = document.getElementById("devices");
    var key = JSON.stringify([access.devices.map(function (d) { return [d.id, d.name, d.address, d.roles]; }), access.modules]);
    if (key === devicesKey) {
      access.devices.forEach(function (d) {
        var cell = devices.querySelector('tr[data-id="' + CSS.escape(d.id) + '"] td.when');
        if (cell) cell.textContent = when(d.lastSeen);
      });
      return;
    }
    devicesKey = key;
    // Nach dem Umschalten einer Rolle bleibt der Fokus auf derselben Stelle der Zeile
    var active = document.activeElement, place = null;
    var activeRow = active && devices.contains(active) ? active.closest("tr[data-id]") : null;
    if (activeRow) place = { id: activeRow.dataset.id, item: Array.prototype.indexOf.call(activeRow.querySelectorAll(focusable), active) };
    devices.replaceChildren(el("span", { class: "label" }, "Paired devices"));
    if (!access.devices.length) {
      devices.append(el("span", { class: "muted" }, "No device is paired yet. Turn on network access, open an address on the phone and type the code."));
      return;
    }
    var table = el("table");
    var head = el("tr");
    // Die Spalten kommen aus der Konfiguration (Monitor, SYS, LLM und die übrigen Module aus stykker.json)
    var columns = access.modules || [];
    ["Device"].concat(columns.map(function (c) { return c.name; }), ["Last seen", ""]).forEach(function (h) { head.append(el("th", null, h)); });
    var thead = el("thead");
    thead.append(head);
    table.append(thead);
    var body = el("tbody");
    access.devices.forEach(function (device) {
      var row = el("tr", { "data-id": device.id });
      var name = el("td");
      name.append(el("b", null, device.name), el("small", { class: "mono" }, device.address || ""));
      row.append(name);
      columns.forEach(function (c) {
        var cell = el("td", { "data-k": c.name });
        cell.append(roleSwitch(device, c.id));
        row.append(cell);
      });
      var remove = el("button", { type: "button", class: "btn" }, "Remove");
      remove.addEventListener("click", function () { post("/api/hub/devices/" + encodeURIComponent(device.id), "DELETE"); });
      var last = el("td"); last.append(remove);
      row.append(el("td", { "data-k": "Last seen", class: "when" }, when(device.lastSeen)), last);
      body.append(row);
    });
    table.append(body);
    devices.append(table);
    if (place) {
      var row = devices.querySelector('tr[data-id="' + CSS.escape(place.id) + '"]');
      var item = row && row.querySelectorAll(focusable)[place.item];
      if (item && !item.disabled) item.focus({ preventScroll: true });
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
      list.append(el("span", { class: "muted" }, "No service yet. Turn on Local Control in the program, copy its URL and add it below."));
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
        serviceCall("/api/hub/services/" + encodeURIComponent(s.id), "DELETE", null, null);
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
    if (target && target.kind === "link") { window.open(target.url, "_blank", "noopener"); return; }
    location.hash = button.dataset.id;
    if (!button.dataset.id) history.replaceState(null, "", location.pathname);
    show();
  });
  window.addEventListener("hashchange", show);
  document.getElementById("down-retry").addEventListener("click", function () { load(); });

  // ── Thema: dasselbe wie im Monitor, und das Modul im Frame folgt ──
  var themeButton = document.getElementById("theme");
  function drawTheme() {
    themeButton.textContent = root.dataset.theme === "titan" ? "Dark" : "Titan";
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
  // Auf der Übersicht am PC kommen Geräte und Wartende schneller: das Handy wartet auf die Freigabe
  setInterval(function () { if (!document.hidden && !offline && !overview.hidden && !document.getElementById("access").hidden) loadAccess(); }, 3000);
  setInterval(tickWaiting, 1000);
})();
