namespace HaulDeck.Net
{
    /// <summary>The page a phone opens to become a deck (served by <see cref="PhoneServer"/>).</summary>
    internal static class PhonePage
    {
        public const string Manifest = """
        {
          "name": "HaulDeck",
          "short_name": "HaulDeck",
          "start_url": "/",
          "display": "standalone",
          "orientation": "any",
          "background_color": "#12100E",
          "theme_color": "#12100E",
          "icons": [ { "src": "/icon.svg", "sizes": "any", "type": "image/svg+xml" } ]
        }
        """;

        public const string Icon = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 96">
          <rect width="96" height="96" rx="20" fill="#F2A541"/>
          <rect x="12" y="30" width="44" height="30" rx="3" fill="#1A1205"/>
          <path d="M58 38h14l10 12v10H58z" fill="#1A1205"/>
          <circle cx="24" cy="66" r="7" fill="#1A1205"/><circle cx="46" cy="66" r="7" fill="#1A1205"/><circle cx="72" cy="66" r="7" fill="#1A1205"/>
        </svg>
        """;

        public const string Html = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no, viewport-fit=cover">
        <meta name="apple-mobile-web-app-capable" content="yes">
        <meta name="mobile-web-app-capable" content="yes">
        <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
        <meta name="theme-color" content="#12100E">
        <link rel="manifest" href="/manifest.json">
        <link rel="icon" href="/icon.svg">
        <link rel="apple-touch-icon" href="/icon.svg">
        <title>HaulDeck</title>
        <style>
          :root { --bg:#12100E; --panel:#1C1916; --line:#2E2924; --text:#ECE6DC; --muted:#A39A8C; --amber:#F2A541; --green:#4CAF6A; --red:#D9534F; --on:#1F3B27; --blue:#5B9BE6; --pink:#D16BD1; }
          * { box-sizing:border-box; -webkit-tap-highlight-color:transparent; -webkit-user-select:none; user-select:none; -webkit-touch-callout:none; }
          html, body { margin:0; height:100%; background:var(--bg); color:var(--text); font-family:system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; overscroll-behavior:none; }
          body { display:flex; flex-direction:column; }
          header { display:flex; align-items:center; gap:10px; padding:calc(10px + env(safe-area-inset-top)) 14px 10px; border-bottom:1px solid var(--line); background:var(--bg); }
          .brand { font-weight:700; font-size:18px; } .brand b { color:var(--amber); }
          .dot { width:10px; height:10px; border-radius:50%; background:var(--muted); flex:none; }
          .dot.ok { background:var(--green); } .dot.bad { background:var(--red); } .dot.wait { background:var(--amber); }
          #link { color:var(--muted); font-size:13px; flex:1; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          #speed { text-align:right; line-height:1.1; }
          #speed b { font-size:26px; color:var(--amber); } #speed small { font-size:12px; color:var(--muted); margin-left:3px; }
          #cruise { font-size:11px; color:var(--green); }
          #awake { background:none; border:1px solid var(--line); color:var(--muted); border-radius:10px; padding:6px 8px; font-size:16px; }
          #awake.on { border-color:var(--amber); color:var(--amber); }
          main { flex:1; overflow-y:auto; padding:12px 12px 16px; -webkit-overflow-scrolling:touch; }
          h2 { font-size:12px; text-transform:uppercase; letter-spacing:.08em; color:var(--muted); margin:14px 4px 8px; font-weight:600; }
          h2:first-child { margin-top:2px; }
          .grid { display:grid; grid-template-columns:repeat(auto-fill, minmax(104px, 1fr)); gap:10px; }
          .grid.big { grid-template-columns:repeat(3, 1fr); }
          .key { background:var(--panel); border:1px solid var(--line); border-radius:14px; min-height:78px; padding:8px; display:flex; align-items:center; justify-content:center; text-align:center; font-size:15px; font-weight:600; color:var(--text); touch-action:none; transition:transform .06s; }
          .grid.big .key { min-height:92px; font-size:22px; }
          .key.on { background:var(--on); border-color:var(--green); }
          .key.down { transform:scale(.95); border-color:var(--amber); }
          .key.off { opacity:.45; }
          .key.preset { border-left:4px solid var(--amber); }
          .key.preset.on { border-left-color:var(--green); }
          .now { background:var(--panel); border:1px solid var(--line); border-left:4px solid var(--blue); border-radius:14px; padding:14px 16px; margin-bottom:6px; }
          .now b { display:block; font-size:18px; } .now span { color:var(--muted); font-size:14px; }
          .bar { height:6px; background:var(--line); border-radius:3px; margin-top:10px; overflow:hidden; } .bar i { display:block; height:100%; background:var(--blue); width:0; }
          .empty { color:var(--muted); line-height:1.5; padding:12px 4px; }
          nav { display:flex; border-top:1px solid var(--line); padding-bottom:env(safe-area-inset-bottom); background:var(--bg); }
          nav button { flex:1; background:none; border:0; color:var(--muted); font-size:14px; font-weight:600; padding:12px 0 10px; border-top:3px solid transparent; }
          nav button.sel { color:var(--text); }
          nav button.sel[data-tab=truck] { border-top-color:var(--amber); }
          nav button.sel[data-tab=music] { border-top-color:var(--blue); }
          nav button.sel[data-tab=presets] { border-top-color:var(--pink); }
          #pair { max-width:360px; margin:10vh auto 0; padding:0 24px; text-align:center; }
          #pair p { color:var(--muted); line-height:1.5; }
          #code { font-size:40px; letter-spacing:14px; text-align:center; width:100%; padding:12px; background:var(--panel); color:var(--text); border:1px solid var(--line); border-radius:14px; margin:16px 0; }
          button.go { width:100%; padding:16px; font-size:17px; font-weight:700; border:0; border-radius:14px; background:var(--amber); color:#1A1205; }
          #err { color:var(--red); min-height:1.4em; }
          .hide { display:none !important; }
          video { position:fixed; width:1px; height:1px; opacity:0; pointer-events:none; }
        </style>
        </head>
        <body>
        <header>
          <div class="brand">Haul<b>Deck</b></div>
          <div class="dot" id="dot"></div>
          <div id="link">Connecting…</div>
          <button id="awake" title="Keep the screen on">☀</button>
          <div id="speed"><b>—</b><div id="cruise"></div></div>
        </header>

        <section id="pair" class="hide">
          <h1>Pair this phone</h1>
          <p>Scan the QR code in HaulDeck on your PC (Settings → Phone as a deck), or type the 4-digit code shown there.</p>
          <input id="code" inputmode="numeric" maxlength="4" autocomplete="off">
          <div id="err"></div>
          <button class="go" id="pairBtn">Pair</button>
        </section>

        <main id="truck" class="hide"></main>
        <main id="music" class="hide"></main>
        <main id="presets" class="hide"></main>
        <nav id="nav" class="hide">
          <button data-tab="truck" class="sel">Truck</button>
          <button data-tab="music">Music</button>
          <button data-tab="presets">Presets</button>
        </nav>
        <video id="wakevid" muted playsinline loop src="/keepawake.mp4"></video>

        <script>
        (() => {
          const $ = id => document.getElementById(id);
          const params = new URLSearchParams(location.search);
          let urlCode = params.get("code") || "";
          if (urlCode) history.replaceState(null, "", "/");   // a home-screen shortcut shouldn't keep an old code
          let ws, token = localStorage.getItem("hauldeck_token") || "", layout = [], presets = [], status = {}, retry = 0, paired = false;
          let tab = localStorage.getItem("hauldeck_tab") || "truck";

          function setLink(text, cls) { $("link").textContent = text; $("dot").className = "dot " + (cls || ""); }

          function connect() {
            setLink("Connecting…", "wait");
            ws = new WebSocket((location.protocol === "https:" ? "wss://" : "ws://") + location.host + "/ws");
            ws.onopen = () => { retry = 0; ws.send(JSON.stringify({ type: "hello", token, code: token ? "" : urlCode })); };
            ws.onmessage = e => { let m; try { m = JSON.parse(e.data); } catch { return; } handle(m); };
            ws.onclose = () => { setLink("Reconnecting…", "bad"); setTimeout(connect, Math.min(5000, 500 + retry++ * 500)); };
          }

          function handle(m) {
            if (m.type === "pair_required") {
              if (token) { token = ""; localStorage.removeItem("hauldeck_token"); if (urlCode) { ws.send(JSON.stringify({ type: "hello", code: urlCode })); return; } }
              paired = false; showTab();
              $("err").textContent = m.wrong ? "That code didn't match. Scan the QR code again, or type the code." : "";
              urlCode = "";
              setLink("Not paired", "wait");
            } else if (m.type === "welcome") {
              token = m.token; localStorage.setItem("hauldeck_token", token);
              paired = true; urlCode = "";
              layout = m.layout || []; presets = m.presets || [];
              buildTruck(); buildMusic(); buildPresets(); showTab();
              setLink(m.pcName, "ok");
            } else if (m.type === "layout") {
              layout = m.layout || []; presets = m.presets || [];
              buildTruck(); buildPresets(); showTab();
            } else if (m.type === "status") {
              status = m.status || {}; paint();
            } else if (m.type === "not_sent") {
              setLink("Not sent: the game isn't connected", "bad");
            }
          }

          $("pairBtn").onclick = () => ws && ws.readyState === 1 && ws.send(JSON.stringify({ type: "hello", code: $("code").value.trim() }));
          $("code").addEventListener("keydown", e => { if (e.key === "Enter") $("pairBtn").click(); });

          // ---------- tabs ----------
          for (const b of document.querySelectorAll("nav button")) b.onclick = () => { tab = b.dataset.tab; localStorage.setItem("hauldeck_tab", tab); showTab(); };
          function showTab() {
            $("pair").classList.toggle("hide", paired);
            $("nav").classList.toggle("hide", !paired);
            if (!presets.length && tab === "presets") tab = "truck";
            document.querySelector("nav [data-tab=presets]").classList.toggle("hide", !presets.length);
            for (const t of ["truck", "music", "presets"]) $(t).classList.toggle("hide", !paired || t !== tab);
            for (const b of document.querySelectorAll("nav button")) b.classList.toggle("sel", b.dataset.tab === tab);
          }

          function send(type, action) { if (ws && ws.readyState === 1) ws.send(JSON.stringify({ type, action })); }
          function buzz() { if (navigator.vibrate) navigator.vibrate(12); }

          // A key that's held for as long as your finger is on it (engine starter, horns, suspension).
          function holdKey(id, label) {
            const k = document.createElement("div");
            k.className = "key"; k.textContent = label; k.dataset.id = id;
            k.addEventListener("pointerdown", e => {
              e.preventDefault(); k.setPointerCapture(e.pointerId);
              k.classList.add("down"); send("down", id); buzz(); wakeUp();
            });
            const lift = () => { if (!k.classList.contains("down")) return; k.classList.remove("down"); send("up", id); };
            k.addEventListener("pointerup", lift);
            k.addEventListener("pointercancel", lift);
            k.addEventListener("lostpointercapture", lift);
            k.addEventListener("contextmenu", e => e.preventDefault());
            return k;
          }

          function buildTruck() {
            const el = $("truck"); el.innerHTML = "";
            let group = null, grid = null;
            for (const a of layout) {
              if (a.id.startsWith("pc_")) continue;   // music keys live on the Music tab
              if (a.group !== group) {
                group = a.group;
                const h = document.createElement("h2"); h.textContent = group; el.appendChild(h);
                grid = document.createElement("div"); grid.className = "grid"; el.appendChild(grid);
              }
              grid.appendChild(holdKey(a.id, a.label));
            }
            if (!el.children.length) el.innerHTML = '<div class="empty">No buttons yet. Pick a layout in HaulDeck on the PC.</div>';
            paint();
          }

          function buildMusic() {
            const el = $("music"); el.innerHTML = "";
            const now = document.createElement("div"); now.className = "now"; now.id = "now";
            now.innerHTML = '<b id="nowApp">Music</b><span id="nowVol"></span><div class="bar"><i id="nowBar"></i></div>';
            el.appendChild(now);
            const rows = [
              ["Playback", [["pc_prev", "⏮"], ["pc_play_pause", "⏯"], ["pc_next", "⏭"]]],
              ["Music app volume", [["pc_app_vol_down", "−"], ["pc_app_mute", "Mute"], ["pc_app_vol_up", "+"]]],
              ["PC volume", [["pc_sys_vol_down", "−"], ["pc_sys_mute", "Mute"], ["pc_sys_vol_up", "+"]]],
            ];
            for (const [title, keys] of rows) {
              const h = document.createElement("h2"); h.textContent = title; el.appendChild(h);
              const g = document.createElement("div"); g.className = "grid big"; el.appendChild(g);
              for (const [id, label] of keys) g.appendChild(holdKey(id, label));
            }
            paint();
          }

          function buildPresets() {
            const el = $("presets"); el.innerHTML = "";
            if (!presets.length) return;
            const h = document.createElement("h2"); h.textContent = "Your presets"; el.appendChild(h);
            const g = document.createElement("div"); g.className = "grid"; el.appendChild(g);
            for (const p of presets) {
              const k = document.createElement("div");
              k.className = "key preset"; k.dataset.preset = p.id;
              k.textContent = (p.repeat ? "↻ " : "") + p.name;
              k.addEventListener("pointerdown", e => {
                e.preventDefault(); k.classList.add("down"); buzz(); wakeUp();
                if (ws && ws.readyState === 1) ws.send(JSON.stringify({ type: "preset", id: p.id }));
              });
              const lift = () => k.classList.remove("down");
              k.addEventListener("pointerup", lift); k.addEventListener("pointercancel", lift);
              k.addEventListener("contextmenu", e => e.preventDefault());
              g.appendChild(k);
            }
            const tip = document.createElement("div"); tip.className = "empty";
            tip.textContent = "↻ presets repeat until you press them again. Make and edit presets in HaulDeck on the PC.";
            el.appendChild(tip);
            paint();
          }

          function paint() {
            const on = new Set(status.on || []), running = new Set(status.running || []);
            const game = !!status.game;
            for (const k of document.querySelectorAll(".key[data-id]")) {
              const id = k.dataset.id;
              k.classList.toggle("on", on.has(id));
              k.classList.toggle("off", !game && !id.startsWith("pc_"));
            }
            for (const k of document.querySelectorAll(".key[data-preset]")) k.classList.toggle("on", running.has(k.dataset.preset));
            $("speed").querySelector("b").innerHTML = game ? Math.round(status.speed || 0) + "<small>" + (status.unit || "mph") + "</small>" : "—";
            $("cruise").textContent = game && status.cruise ? "Cruise " + status.cruise : "";
            const mu = status.music || {};
            if ($("nowApp")) {
              $("nowApp").textContent = mu.app || "No music app picked";
              $("nowVol").textContent = mu.app ? (mu.volume == null ? "Not playing right now" : "Volume " + mu.volume + "%") : "Pick it in HaulDeck on the PC (Home → Music).";
              $("nowBar").style.width = (mu.volume || 0) + "%";
            }
            if (paired && ws && ws.readyState === 1) {
              if (status.link === false) setLink("Game PC not connected", "bad");
              else if (!game) setLink("Game not running", "wait");
              else setLink(status.name || "Connected", "ok");
            }
          }

          // ---------- keep the screen on ----------
          // Phones only allow the proper "wake lock" on secure (https) pages. On the home network
          // we're plain http, so we fall back to quietly looping a tiny silent video.
          let awake = localStorage.getItem("hauldeck_awake") === "1", lock = null;
          async function wakeUp() {
            if (!awake) return;
            try { if ("wakeLock" in navigator && window.isSecureContext) { if (!lock) { lock = await navigator.wakeLock.request("screen"); lock.onrelease = () => lock = null; } return; } } catch {}
            const v = $("wakevid"); if (v.paused) v.play().catch(() => {});
          }
          function sleepOk() { const v = $("wakevid"); v.pause(); if (lock) { lock.release(); lock = null; } }
          function paintAwake() { $("awake").classList.toggle("on", awake); $("awake").title = awake ? "Screen stays on (tap to turn off)" : "Keep the screen on"; }
          $("awake").onclick = () => { awake = !awake; localStorage.setItem("hauldeck_awake", awake ? "1" : "0"); paintAwake(); awake ? wakeUp() : sleepOk(); };
          document.addEventListener("visibilitychange", () => { if (document.visibilityState === "visible") wakeUp(); });
          document.addEventListener("pointerdown", wakeUp, { passive: true });
          paintAwake();

          showTab();
          connect();
        })();
        </script>
        </body>
        </html>
        """;
    }
}
