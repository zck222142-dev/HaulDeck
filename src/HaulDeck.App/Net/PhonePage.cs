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
          :root { --bg:#12100E; --panel:#1C1916; --line:#2E2924; --text:#ECE6DC; --muted:#A39A8C; --amber:#F2A541; --green:#4CAF6A; --red:#D9534F; --on:#1F3B27; }
          * { box-sizing:border-box; -webkit-tap-highlight-color:transparent; -webkit-user-select:none; user-select:none; -webkit-touch-callout:none; }
          html, body { margin:0; height:100%; background:var(--bg); color:var(--text); font-family:system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; overscroll-behavior:none; }
          header { display:flex; align-items:center; gap:12px; padding:calc(10px + env(safe-area-inset-top)) 16px 10px; border-bottom:1px solid var(--line); position:sticky; top:0; background:var(--bg); z-index:2; }
          .brand { font-weight:700; font-size:18px; } .brand b { color:var(--amber); }
          .dot { width:10px; height:10px; border-radius:50%; background:var(--muted); flex:none; }
          .dot.ok { background:var(--green); } .dot.bad { background:var(--red); } .dot.wait { background:var(--amber); }
          #link { color:var(--muted); font-size:13px; flex:1; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          #speed { font-size:26px; font-weight:700; color:var(--amber); } #speed small { font-size:12px; color:var(--muted); font-weight:400; margin-left:3px; }
          main { padding:12px 12px calc(16px + env(safe-area-inset-bottom)); }
          h2 { font-size:12px; text-transform:uppercase; letter-spacing:.08em; color:var(--muted); margin:14px 4px 8px; font-weight:600; }
          .grid { display:grid; grid-template-columns:repeat(auto-fill, minmax(104px, 1fr)); gap:10px; }
          .key { background:var(--panel); border:1px solid var(--line); border-radius:14px; min-height:78px; padding:8px; display:flex; align-items:center; justify-content:center; text-align:center; font-size:15px; font-weight:600; color:var(--text); touch-action:none; transition:transform .06s; }
          .key.on { background:var(--on); border-color:var(--green); }
          .key.down { transform:scale(.95); border-color:var(--amber); }
          .key.miss { border-color:var(--red); }
          .key.off { opacity:.45; }
          #pair { max-width:360px; margin:12vh auto 0; padding:0 24px; text-align:center; }
          #pair p { color:var(--muted); line-height:1.5; }
          #code { font-size:40px; letter-spacing:14px; text-align:center; width:100%; padding:12px; background:var(--panel); color:var(--text); border:1px solid var(--line); border-radius:14px; margin:16px 0; }
          button.go { width:100%; padding:16px; font-size:17px; font-weight:700; border:0; border-radius:14px; background:var(--amber); color:#1A1205; }
          #err { color:var(--red); min-height:1.4em; }
          .hide { display:none !important; }
        </style>
        </head>
        <body>
        <header>
          <div class="brand">Haul<b>Deck</b></div>
          <div class="dot" id="dot"></div>
          <div id="link">Connecting…</div>
          <div id="speed">—</div>
        </header>

        <section id="pair" class="hide">
          <h1>Pair this phone</h1>
          <p>Type the 4-digit code shown in HaulDeck on your PC (Home → Phone).</p>
          <input id="code" inputmode="numeric" maxlength="4" autocomplete="off">
          <div id="err"></div>
          <button class="go" id="pairBtn">Pair</button>
        </section>

        <main id="deck" class="hide"></main>

        <script>
        (() => {
          const $ = id => document.getElementById(id);
          let ws, token = localStorage.getItem("hauldeck_token") || "", layout = [], status = {}, retry = 0;

          function setLink(text, cls) { $("link").textContent = text; $("dot").className = "dot " + (cls || ""); }

          function connect() {
            setLink("Connecting…", "wait");
            ws = new WebSocket((location.protocol === "https:" ? "wss://" : "ws://") + location.host + "/ws");
            ws.onopen = () => { retry = 0; ws.send(JSON.stringify({ type: "hello", token })); };
            ws.onmessage = e => { let m; try { m = JSON.parse(e.data); } catch { return; } handle(m); };
            ws.onclose = () => { setLink("Reconnecting…", "bad"); setTimeout(connect, Math.min(5000, 500 + retry++ * 500)); };
          }

          function handle(m) {
            if (m.type === "pair_required") {
              if (token) { token = ""; localStorage.removeItem("hauldeck_token"); }
              $("deck").classList.add("hide"); $("pair").classList.remove("hide");
              $("err").textContent = m.wrong ? "That code didn't match. Try again." : "";
              setLink("Not paired", "wait");
            } else if (m.type === "welcome") {
              token = m.token; localStorage.setItem("hauldeck_token", token);
              $("pair").classList.add("hide"); $("deck").classList.remove("hide");
              layout = m.layout || []; build();
              setLink(m.pcName, "ok");
            } else if (m.type === "layout") {
              layout = m.layout || []; build();
            } else if (m.type === "status") {
              status = m.status || {}; paint();
            } else if (m.type === "not_sent") {
              setLink("Not sent: the game isn't connected", "bad");
            }
          }

          $("pairBtn").onclick = () => ws && ws.readyState === 1 && ws.send(JSON.stringify({ type: "hello", code: $("code").value.trim() }));
          $("code").addEventListener("keydown", e => { if (e.key === "Enter") $("pairBtn").click(); });

          function send(type, action) { if (ws && ws.readyState === 1) ws.send(JSON.stringify({ type, action })); }

          function build() {
            const deck = $("deck"); deck.innerHTML = "";
            let group = null, grid = null;
            for (const a of layout) {
              if (a.group !== group) {
                group = a.group;
                const h = document.createElement("h2"); h.textContent = group; deck.appendChild(h);
                grid = document.createElement("div"); grid.className = "grid"; deck.appendChild(grid);
              }
              const k = document.createElement("div");
              k.className = "key"; k.textContent = a.label; k.dataset.id = a.id;
              // Held for as long as your finger is on it (engine starter, horns, suspension); a quick tap is a tap.
              k.addEventListener("pointerdown", e => {
                e.preventDefault(); k.setPointerCapture(e.pointerId);
                k.classList.add("down"); send("down", a.id);
                if (navigator.vibrate) navigator.vibrate(12);
              });
              const lift = () => { if (!k.classList.contains("down")) return; k.classList.remove("down"); send("up", a.id); };
              k.addEventListener("pointerup", lift);
              k.addEventListener("pointercancel", lift);
              k.addEventListener("lostpointercapture", lift);
              k.addEventListener("contextmenu", e => e.preventDefault());
              grid.appendChild(k);
            }
            paint();
          }

          function paint() {
            const on = new Set(status.on || []);
            const game = !!status.game;
            for (const k of document.querySelectorAll(".key")) {
              const id = k.dataset.id;
              k.classList.toggle("on", on.has(id));
              k.classList.toggle("off", !game && !id.startsWith("pc_"));
            }
            $("speed").innerHTML = game ? Math.round(status.speed || 0) + "<small>" + (status.unit || "mph") + "</small>" : "—";
            if (token && ws && ws.readyState === 1) {
              if (status.link === false) setLink("Game PC not connected", "bad");
              else if (!game) setLink("Game not running", "wait");
              else setLink(status.name || "Connected", "ok");
            }
          }

          connect();
        })();
        </script>
        </body>
        </html>
        """;
    }
}
