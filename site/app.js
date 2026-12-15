// Ballast for Windows site: the theme, the taskbar, and a working copy of the popup with demo data.
(function () {
  "use strict";
  var $ = function (id) { return document.getElementById(id); };
  var root = document.documentElement;
  var reduceMotion = matchMedia("(prefers-reduced-motion: reduce)").matches;
  var SHOTS = "https://raw.githubusercontent.com/chrisdfennell/ballast-windows/screenshots/";

  // ---------- Theme ----------
  $("theme").addEventListener("click", function () {
    var t = root.dataset.theme === "dark" ? "light" : "dark";
    root.dataset.theme = t;
    localStorage.setItem("ballast-theme", t);
    showShot(currentShot);
  });

  // ---------- Clock ----------
  function tick() {
    var d = new Date();
    $("clock-time").textContent = d.toLocaleTimeString("en-US", { hour: "numeric", minute: "2-digit" });
    $("clock-date").textContent = d.toLocaleDateString("en-US");
  }
  tick(); setInterval(tick, 15000);

  // ---------- Toast ----------
  var toastTimer;
  function toast(text) {
    var t = $("toast");
    t.textContent = text; t.classList.add("show");
    clearTimeout(toastTimer); toastTimer = setTimeout(function () { t.classList.remove("show"); }, 3200);
  }

  // ---------- The popup (same demo data as `Ballast.exe --demo`) ----------
  var containers = [
    { g: "ARR", name: "radarr", state: "ok", url: "http://nas.local:7878" },
    { g: "ARR", name: "sonarr", state: "ok", url: "http://nas.local:8989", update: "Version 4.0.20.3014 available, running 4.0.19.2979" },
    { g: "HOME", name: "homeassistant", state: "amber", sub: "Restarting (4 restarts)", url: "http://nas.local:8123" },
    { g: "IMMICH", name: "postgres", state: "amber", sub: "Running, healthcheck failing" },
    { g: "IMMICH", name: "server", state: "ok", url: "http://nas.local:2283" },
    { g: "OTHER", name: "jellyfin", state: "ok", url: "http://nas.local:8096" },
    { g: "OTHER", name: "plex", state: "ok", url: "http://nas.local:32400" },
    { g: "OTHER", name: "uptime-kuma", state: "ok", url: "http://nas.local:3001" },
    { g: "OTHER", name: "vaultwarden", state: "ok", url: "http://nas.local:8222", update: "Newer image available" },
    { g: "OTHER", name: "transmission", state: "off", sub: "Exited 2 hours ago", url: "http://nas.local:9091" }
  ];
  var tab = "running", filter = "";
  var ICON = {
    open: '<svg viewBox="0 0 16 16"><path d="M9 3h4v4M13 3 7.5 8.5M11.5 9.5V13H3V4.5h3.5"/></svg>',
    restart: '<svg viewBox="0 0 16 16"><path d="M13 8a5 5 0 1 1-1.5-3.6M13 2.5v2.4h-2.4"/></svg>',
    stop: '<svg viewBox="0 0 16 16"><rect x="4" y="4" width="8" height="8" rx="1"/></svg>',
    start: '<svg viewBox="0 0 16 16"><path d="M5 3.5v9l7-4.5z"/></svg>'
  };

  function subline(c) {
    if (c.busy) return c.busy;
    if (c.sub) return c.sub;
    return c.update || c.url || "Running";
  }
  function summary() {
    var running = containers.filter(function (c) { return c.state !== "off"; });
    var attention = running.filter(function (c) { return c.state === "amber" || c.state === "down"; }).length;
    var updates = running.filter(function (c) { return c.update; }).length;
    var parts = [running.length + " running"];
    if (attention) parts.push(attention + (attention === 1 ? " needs" : " need") + " attention");
    if (updates) parts.push(updates + (updates === 1 ? " update" : " updates"));
    $("pop-summary").textContent = parts.join(", ");
    $("n-running").textContent = running.length;
    $("n-stopped").textContent = containers.length - running.length;
    $("tray-ballast").querySelector(".tray-dot").className = "tray-dot" + (attention ? "" : " ok");
    $("pc-line").textContent = running.length + " running" + (attention ? ", " + attention + " need attention" : ", all healthy");
  }

  function button(kind, label, fn) {
    var b = document.createElement("button");
    b.type = "button"; b.innerHTML = ICON[kind]; b.title = label; b.setAttribute("aria-label", label + " " + this);
    b.addEventListener("click", function (e) { e.stopPropagation(); fn(); });
    return b;
  }

  function render() {
    var list = $("pop-list");
    list.textContent = "";
    var shown = containers.filter(function (c) {
      return (tab === "running") === (c.state !== "off") && c.name.indexOf(filter) !== -1;
    });
    if (!shown.length) {
      var e = document.createElement("div"); e.className = "empty";
      e.textContent = filter ? "Nothing matches “" + filter + "”." : "Nothing is stopped.";
      list.appendChild(e);
    }
    var group = null;
    shown.forEach(function (c) {
      if (c.g !== group && tab === "running") {
        group = c.g;
        var h = document.createElement("div"); h.className = "group"; h.textContent = group; list.appendChild(h);
      }
      var row = document.createElement("div");
      row.className = "row"; row.tabIndex = 0;
      row.innerHTML = '<span class="dot"></span><div><div class="name"></div><div class="sub"></div></div><div class="acts"></div>';
      row.querySelector(".dot").className = "dot" + (c.state === "ok" ? "" : " " + c.state);
      row.querySelector(".name").textContent = c.name;
      if (c.update) row.querySelector(".name").appendChild(document.createElement("i")).title = "Newer image available";
      row.querySelector(".sub").textContent = subline(c);
      var acts = row.querySelector(".acts");
      if (c.busy) {
        acts.innerHTML = '<button type="button" disabled aria-label="Working">' + ICON.restart.replace("<svg", '<svg class="spin"') + "</button>";
      } else if (c.state === "off") {
        acts.appendChild(button.call(c.name, "start", "Start", function () { act(c, "start"); }));
      } else {
        if (c.url) acts.appendChild(button.call(c.name, "open", "Open", function () { open(c); }));
        acts.appendChild(button.call(c.name, "restart", "Restart", function () { act(c, "restart"); }));
        acts.appendChild(button.call(c.name, "stop", "Stop", function () { act(c, "stop"); }));
      }
      row.addEventListener("click", function () { if (c.state !== "off" && !c.busy) open(c); });
      row.addEventListener("keydown", function (e) { if (e.key === "Enter") row.click(); });
      list.appendChild(row);
    });
    summary();
  }

  function open(c) {
    if (c.url) toast("In the app, this opens " + c.url + " in your browser.");
  }

  function act(c, what) {
    c.busy = what === "restart" ? "Restarting…" : what === "stop" ? "Stopping…" : "Starting…";
    if (what !== "stop") c.state = "amber";
    render();
    setTimeout(function () {
      c.busy = null;
      if (what === "stop") { c.state = "off"; c.sub = "Exited just now"; }
      else { c.state = "ok"; c.sub = c.url ? null : "Up a few seconds"; }
      render();
      $("pop-foot").textContent = "Updated just now · via nas.local";
    }, reduceMotion ? 400 : 2200);
  }

  Array.prototype.forEach.call(document.querySelectorAll(".pop-tabs button"), function (b) {
    b.addEventListener("click", function () {
      tab = b.dataset.tab;
      Array.prototype.forEach.call(document.querySelectorAll(".pop-tabs button"), function (o) {
        o.setAttribute("aria-selected", String(o === b));
      });
      render();
    });
  });
  $("pop-filter").addEventListener("input", function (e) { filter = e.target.value.trim().toLowerCase(); render(); });

  var popup = $("popup"), trayBtn = $("tray-ballast"), userOpened = false;
  function setPopup(show, byUser) {
    if (show === !popup.hidden) return;
    popup.hidden = !show;
    trayBtn.setAttribute("aria-expanded", String(show));
    if (show) { popup.classList.remove("opening"); void popup.offsetWidth; popup.classList.add("opening"); }
    if (byUser !== undefined) userOpened = show && byUser;
  }
  trayBtn.addEventListener("click", function () { setPopup(popup.hidden, true); });
  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape") setPopup(false, true);
    if (e.ctrlKey && e.altKey && (e.key === "b" || e.key === "B")) { setPopup(popup.hidden, true); }
    if (e.ctrlKey && (e.key === "f" || e.key === "F") && !popup.hidden) { e.preventDefault(); $("pop-filter").focus(); }
  });
  // Like a Windows flyout, a click anywhere else closes it.
  document.addEventListener("pointerdown", function (e) {
    if (!popup.hidden && !popup.contains(e.target) && !e.target.closest(".taskbar")) setPopup(false, true);
  });

  // On a wide screen the first view is a desktop with the popup open; it tucks away as you scroll on,
  // unless you opened it yourself.
  var wide = matchMedia("(min-width: 1000px)");
  new IntersectionObserver(function (entries) {
    var inView = entries[0].isIntersecting;
    if (inView && wide.matches && !userOpened) setPopup(true);
    if (!inView && !userOpened) setPopup(false);
  }, { threshold: 0.45 }).observe($("top"));
  render();

  // ---------- Taskbar: light up the section you're in ----------
  var links = document.querySelectorAll(".apps a");
  var secObs = new IntersectionObserver(function (entries) {
    entries.forEach(function (en) {
      if (en.isIntersecting) Array.prototype.forEach.call(links, function (a) { a.classList.toggle("on", a.dataset.sec === en.target.id); });
    });
  }, { rootMargin: "-45% 0px -50% 0px" });
  ["top", "how", "setup", "features", "privacy", "download"].forEach(function (id) { secObs.observe($(id)); });

  // ---------- How it works: a check every 30 seconds ----------
  var left = 3;
  function check() {
    var pulse = $("pulse"), led = $("agent-led"), line = $("agent-line");
    if (!reduceMotion) { pulse.classList.remove("go"); void pulse.offsetWidth; pulse.classList.add("go"); }
    setTimeout(function () { led.className = "led busy"; line.textContent = "ballast-agent: reading Docker"; }, 650);
    setTimeout(function () { led.className = "led"; line.textContent = "ballast-agent: not running"; $("count").textContent = "updated just now"; }, 1500);
  }
  setInterval(function () {
    left -= 1;
    if (left <= 0) { check(); left = 30; return; }
    if (left < 29) $("count").textContent = "next check in " + left + " s";
  }, 1000);

  // ---------- Setup: steps switch the screenshot ----------
  var currentShot = "setup-2";
  function showShot(name) {
    currentShot = name;
    $("setup-shot").src = SHOTS + name + (root.dataset.theme === "dark" ? "-dark" : "") + ".png";
  }
  Array.prototype.forEach.call(document.querySelectorAll(".steps [role=tab]"), function (b) {
    b.addEventListener("click", function () {
      Array.prototype.forEach.call(document.querySelectorAll(".steps [role=tab]"), function (o) {
        o.setAttribute("aria-selected", String(o === b));
      });
      showShot(b.dataset.shot);
    });
  });
  showShot(currentShot);

  // ---------- Download: name the newest release's files ----------
  fetch("https://api.github.com/repos/chrisdfennell/ballast-windows/releases/latest")
    .then(function (r) { return r.ok ? r.json() : null; })
    .then(function (rel) {
      if (!rel || !rel.assets) return;
      $("version").textContent = " " + rel.tag_name;
      rel.assets.forEach(function (a) {
        var key = /^Ballast-Setup-.*\.exe$/.test(a.name) ? "setup" : /^Ballast-[\d.]+-x64\.exe$/.test(a.name) ? "exe" : null;
        if (!key) return;
        $("dl-" + key).href = a.browser_download_url;
        $("name-" + key).textContent = a.name;
      });
    })
    .catch(function () { /* the links already point at the release page */ });
})();
