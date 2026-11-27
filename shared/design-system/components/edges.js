/* Stykker edges: a row or table that scrolls sideways fades out at the edge where more content waits, so the user sees
   it goes on. Mark the scrolling element with data-edges (every .hw-scroll counts too); this script sets the classes
   more-l / more-r on it, and bundle.css / hardware.css draw the fade. It checks again after scrolling, resizing,
   turning the device and every change of the page, batched to one check per frame.
   Use: <nav data-edges>…</nav> plus <script src="/ds/components/edges.js"></script> (defer or at the end of body).
   Stykker.edges() runs the check by hand.
   Gemeinsam für Hub, SYS, LLM und Home (vorher je eine eigene Fassung in hub.js, sys.js und Homes touch.js). */
(function () {
  var SELECTOR = "[data-edges], .hw-scroll";
  var queued = false;

  function mark() {
    queued = false;
    var list = document.querySelectorAll(SELECTOR);
    for (var i = 0; i < list.length; i++) {
      var el = list[i];
      var max = el.scrollWidth - el.clientWidth;
      el.classList.toggle("more-l", max > 4 && el.scrollLeft > 4);
      el.classList.toggle("more-r", max > 4 && max - el.scrollLeft > 4);
    }
  }

  function later() {
    if (queued) return;
    queued = true;
    requestAnimationFrame(mark);
  }

  function start() {
    document.addEventListener("scroll", later, { capture: true, passive: true });
    window.addEventListener("resize", later);
    window.addEventListener("orientationchange", later);
    // Neue Zeilen und Spalten (Blazor, Neuzeichnen in JS). Die eigenen Klassen ändern nichts an der Liste der Kinder.
    new MutationObserver(later).observe(document.body, { childList: true, subtree: true, characterData: true });
    later();
  }

  window.Stykker = window.Stykker || {};
  window.Stykker.edges = mark;
  if (document.body) start();
  else document.addEventListener("DOMContentLoaded", start);
})();
