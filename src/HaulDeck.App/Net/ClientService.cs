using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    public enum LinkState { Idle, Connecting, NeedsPairingCode, Connected, Failed }

    /// <summary>
    /// Runs on the deck PC.
    ///  * Connects to the Host over the LAN (pairing code the first time, saved token after).
    ///  * Serves the deck plugin on 127.0.0.1:47803: sends it the chosen layout and live truck
    ///    state, and forwards its button presses to the Host.
    /// </summary>
    public sealed class ClientService : IDisposable
    {
        public event Action StatusChanged;

        /// <summary>Runs user presets (keys and dials).</summary>
        public PresetRunner Presets { get; }

        public ClientService()
        {
            Presets = new PresetRunner(this);
            Presets.Changed += () => { BroadcastPresets(); Raise(); };
        }

        public LinkState State { get; private set; } = LinkState.Idle;
        public string StatusText { get; private set; } = "";
        public string HostName { get; private set; } = "";
        public bool GameConnected { get; private set; }
        public TruckState LastState { get; private set; }
        public bool DeckPluginConnected => _decks.Any(d => !d.IsClosed);
        public string LastPairError { get; private set; }

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<LineConnection> _decks = new List<LineConnection>();
        private readonly object _decksLock = new object();
        private LineConnection _host;
        private CancellationTokenSource _linkCts;
        private TaskCompletionSource<string> _pairCode;
        private string _lastStateLine;

        public void Start()
        {
            _ = Task.Run(DeckServerLoop);
            var s = Settings.Current;
            if (!string.IsNullOrEmpty(s.PairToken) && !string.IsNullOrEmpty(s.PairedHostAddress))
                ConnectTo(s.PairedHostAddress, AppInfo.LanPort, s.PairedHostName);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _linkCts?.Cancel();
            _host?.Dispose();
            lock (_decksLock) foreach (var d in _decks) d.Dispose();
        }

        private void Set(LinkState state, string text)
        {
            State = state;
            StatusText = text;
            Raise();
        }

        private void Raise() { try { StatusChanged?.Invoke(); } catch { } }

        // ================= host link =================

        /// <summary>Starts (or restarts) a connection that keeps retrying until cancelled.</summary>
        public void ConnectTo(string address, int port, string displayName)
        {
            _linkCts?.Cancel();
            _host?.Dispose();
            _linkCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var ct = _linkCts.Token;
            HostName = string.IsNullOrEmpty(displayName) ? address : displayName;
            _ = Task.Run(() => LinkLoop(address, port, ct));
        }

        public void SubmitPairingCode(string code) => _pairCode?.TrySetResult(code);

        private async Task LinkLoop(string address, int port, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                Set(LinkState.Connecting, $"Connecting to {HostName}…");
                bool hardFail = false;
                try
                {
                    // Use the chosen Wi-Fi/wired connection, if one was picked.
                    var selected = NetworkAdapters.Selected();
                    var tcp = selected != null ? new TcpClient(new IPEndPoint(selected.Address, 0)) : new TcpClient();
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(4));
                        await tcp.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
                    }
                    _host = new LineConnection(tcp);
                    hardFail = !await RunSessionAsync(_host, address, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    Log.Write("Host connect failed: " + ex.Message);
                }

                _host?.Dispose();
                Presets.StopAll();
                Services.KeepAwake.Driving = false;
                GameConnected = false;
                LastState = null;
                _lastStateLine = null;
                BroadcastToDecks(JsonSerializer.Serialize(new { type = "link", connected = false }));

                if (hardFail)
                {
                    Set(LinkState.Failed, LastPairError ?? "Pairing was cancelled.");
                    return;   // wait for the user to try again
                }
                Set(LinkState.Connecting, $"Can't reach {HostName}. Retrying…");
                var wait = _quickRetry ? 300 : 3000;
                _quickRetry = false;
                using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _retryNow.Token))
                    try { await Task.Delay(wait, waitCts.Token).ConfigureAwait(false); } catch { if (ct.IsCancellationRequested) return; }
                if (_retryNow.IsCancellationRequested) _retryNow = new CancellationTokenSource();
            }
        }

        /// <summary>Returns false if pairing failed (don't auto-retry), true for normal disconnects.</summary>
        private async Task<bool> RunSessionAsync(LineConnection conn, string address, CancellationToken ct)
        {
            var s = Settings.Current;
            _lastHeard = DateTime.UtcNow;
            conn.Send(new { type = "hello", clientId = s.ClientId, clientName = Environment.MachineName, token = s.PairToken, version = AppInfo.Version.ToString(3) });

            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _ = Task.Run(async () =>
            {
                while (!pingCts.IsCancellationRequested && !conn.IsClosed)
                {
                    try { await Task.Delay(2000, pingCts.Token).ConfigureAwait(false); } catch { return; }
                    conn.Send("{\"type\":\"ping\"}");
                }
            });

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    // While waiting for the user to type a code there is no traffic, so allow a long wait.
                    var timeout = State == LinkState.NeedsPairingCode ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(7);
                    var line = await conn.ReadLineAsync(timeout, ct).ConfigureAwait(false);
                    if (line == null) return true;
                    _lastHeard = DateTime.UtcNow;

                    var type = LineConnection.TypeOf(line, out var doc);
                    using (doc)
                    {
                        switch (type)
                        {
                            case "pair_required":
                                LastPairError = null;
                                var code = await AskForCodeAsync(ct).ConfigureAwait(false);
                                if (code == null) { LastPairError = "Pairing was cancelled."; return false; }
                                conn.Send(new { type = "pair", code });
                                Set(LinkState.Connecting, "Checking code…");
                                break;

                            case "pair_failed":
                                var left = doc.RootElement.TryGetProperty("attemptsLeft", out var a) ? a.GetInt32() : 0;
                                if (left <= 0) { LastPairError = "Too many wrong codes. Try again."; return false; }
                                LastPairError = $"That code didn't match. {left} tries left.";
                                var retry = await AskForCodeAsync(ct).ConfigureAwait(false);
                                if (retry == null) { LastPairError = "Pairing was cancelled."; return false; }
                                conn.Send(new { type = "pair", code = retry });
                                Set(LinkState.Connecting, "Checking code…");
                                break;

                            case "paired":
                                s.PairToken = LineConnection.Str(doc, "token") ?? "";
                                s.PairedHostId = LineConnection.Str(doc, "hostId") ?? "";
                                s.PairedHostName = LineConnection.Str(doc, "hostName") ?? HostName;
                                s.PairedHostAddress = address;
                                s.Save();
                                HostName = s.PairedHostName;
                                break;

                            case "welcome":
                                HostName = LineConnection.Str(doc, "hostName") ?? HostName;
                                GameConnected = doc.RootElement.TryGetProperty("gameConnected", out var gc) && gc.GetBoolean();
                                if (s.PairedHostAddress != address) { s.PairedHostAddress = address; s.Save(); }
                                Set(LinkState.Connected, $"Connected to {HostName}");
                                FlushQueuedInputs();
                                BroadcastToDecks(JsonSerializer.Serialize(new { type = "link", connected = true, hostName = HostName }));
                                break;

                            case "game":
                                GameConnected = doc.RootElement.TryGetProperty("connected", out var c) && c.GetBoolean();
                                Raise();
                                BroadcastToDecks(line);
                                break;

                            case "fullmap":   // the game PC has a full road map: fetch it if ours is different
                            {
                                var game = LineConnection.Str(doc, "game") ?? "";
                                var id = LineConnection.Str(doc, "id") ?? "";
                                var have = HaulCore.Map.FullMap.ReadId(HaulCore.Map.FullMap.FileFor(game));
                                if (have != id)
                                {
                                    _mapDownload = new System.IO.MemoryStream();
                                    _mapDownloadId = id;
                                    FullMapStatus = "Getting the full map from the game PC…";
                                    conn.Send(new { type = "fullmap_get", id });
                                    Raise();
                                }
                                else FullMapStatus = "Full map ready";
                                break;
                            }

                            case "fullmap_chunk":
                            {
                                if (_mapDownload == null || LineConnection.Str(doc, "id") != _mapDownloadId) break;
                                var index = doc.RootElement.GetProperty("index").GetInt32();
                                var count = doc.RootElement.GetProperty("count").GetInt32();
                                var bytes = Convert.FromBase64String(LineConnection.Str(doc, "data") ?? "");
                                _mapDownload.Write(bytes, 0, bytes.Length);
                                FullMapStatus = $"Getting the full map from the game PC… {100 * (index + 1) / count}%";
                                if (index + 1 >= count)
                                {
                                    var game = LineConnection.Str(doc, "game") ?? "";
                                    var path = HaulCore.Map.FullMap.FileFor(game);
                                    System.IO.File.WriteAllBytes(path + ".download", _mapDownload.ToArray());
                                    System.IO.File.Move(path + ".download", path, overwrite: true);
                                    _mapDownload = null;
                                    FullMapStatus = "Full map ready";
                                    Log.Write("Full map received for " + game);
                                    try { FullMapChanged?.Invoke(); } catch { }
                                }
                                Raise();
                                break;
                            }

                            case "hello":     // game plugin hello, relayed by the host
                                GameConnected = true;
                                Raise();
                                BroadcastToDecks(line);
                                break;

                            case "state":
                                GameConnected = true;
                                _lastStateLine = line;
                                LastState = TruckState.Parse(line) ?? LastState;
                                if (LastState != null) HaulDeck.Map.MapStore.For(LastState.Game).Feed(LastState);
                                Services.KeepAwake.Driving = LastState?.SdkActive == true;
                                Raise();
                                BroadcastToDecks(line);
                                break;
                        }
                    }
                }
                return true;
            }
            finally
            {
                pingCts.Cancel();
            }
        }

        private async Task<string> AskForCodeAsync(CancellationToken ct)
        {
            _pairCode = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Set(LinkState.NeedsPairingCode, "Enter the 4-digit code shown on the game PC.");
            using (ct.Register(() => _pairCode.TrySetResult(null)))
                return await _pairCode.Task.ConfigureAwait(false);
        }

        public void CancelPairing() => _pairCode?.TrySetResult(null);

        public void Forget()
        {
            _linkCts?.Cancel();
            _host?.Dispose();
            var s = Settings.Current;
            s.PairToken = "";
            s.PairedHostId = "";
            s.PairedHostAddress = "";
            s.PairedHostName = "";
            s.Save();
            Set(LinkState.Idle, "");
        }

        /// <summary>Quick tap.</summary>
        public bool Press(string action, string source = "app") => SendInput("press", action, source);

        /// <summary>Press and hold until <see cref="Up"/> (engine starter, suspension, trailer brake…).</summary>
        public bool Down(string action, string source = "app") => SendInput("down", action, source);

        public bool Up(string action, string source = "app") => SendInput("up", action, source);

        // ---- "Recent presses" list for troubleshooting ----
        private readonly LinkedList<string> _recent = new LinkedList<string>();

        public string[] RecentInputs
        {
            get { lock (_recent) return _recent.ToArray(); }
        }

        // Presses made while the link was briefly down, sent when it comes back (if still fresh).
        private readonly List<(DateTime At, string Type, string Action)> _queue = new List<(DateTime, string, string)>();
        private volatile bool _quickRetry;

        // Full road map from the game PC
        private System.IO.MemoryStream _mapDownload;
        private string _mapDownloadId;
        public string FullMapStatus { get; private set; } = "";
        public event Action FullMapChanged;
        private DateTime _lastHeard = DateTime.UtcNow;
        private CancellationTokenSource _retryNow = new CancellationTokenSource();
        private static readonly TimeSpan QueueMaxAge = TimeSpan.FromSeconds(4);

        private void FlushQueuedInputs()
        {
            List<(DateTime At, string Type, string Action)> items;
            lock (_queue) { items = _queue.ToList(); _queue.Clear(); }
            var now = DateTime.UtcNow;
            var host = _host;
            foreach (var (at, type, action) in items)
            {
                // Old taps are dropped (a light toggling 10 s late would be confusing),
                // but a release is always sent so nothing stays held.
                if (type != "up" && now - at > QueueMaxAge) continue;
                host?.Send(new { type, action });
                lock (_recent) _recent.AddFirst($"{DateTime.Now:HH:mm:ss.fff}  {"resend",-6}  {(type == "press" ? "tap" : type == "down" ? "hold" : "release"),-7}  {Catalog.Find(action)?.Label ?? action}");
            }
            if (items.Count > 0) Raise();
        }

        private bool SendInput(string type, string action, string source)
        {
            bool ok;
            var queued = false;
            if (action != null && action.StartsWith("pc_"))
            {
                // Deck PC controls (music, volume): handled right here, never sent to the truck.
                ok = true;
                if (type != "up") Services.PcExtras.HandleKey(action);
                PushPcStatusSoon();
            }
            else
            {
                var host = _host;
                // The game PC normally talks every second or two. If it's been quiet for a while the
                // link is probably dead (e.g. a PC woke from sleep), so reconnect instead of sending
                // into nowhere.
                if (host != null && !host.IsClosed && State == LinkState.Connected && DateTime.UtcNow - _lastHeard > TimeSpan.FromSeconds(4.5))
                {
                    Log.Write("Link silent for " + (DateTime.UtcNow - _lastHeard).TotalSeconds.ToString("0.0") + " s on input; reconnecting");
                    host.Dispose();
                }
                ok = host != null && !host.IsClosed && State == LinkState.Connected && host.Send(new { type, action });
                if (!ok && State != LinkState.Idle && State != LinkState.Failed)
                {
                    // The link dropped for a moment (Wi-Fi power saving, a PC waking up…).
                    // Keep the press for a few seconds and send it as soon as the link is back.
                    lock (_queue)
                    {
                        _queue.Add((DateTime.UtcNow, type, action));
                        while (_queue.Count > 20) _queue.RemoveAt(0);
                    }
                    queued = true;
                    _quickRetry = true;
                    try { _retryNow.Cancel(); } catch { }   // don't wait for the normal retry delay
                }
            }

            var label = Catalog.Find(action)?.Label ?? action;
            var verb = type == "press" ? "tap" : type == "down" ? "hold" : "release";
            lock (_recent)
            {
                _recent.AddFirst($"{DateTime.Now:HH:mm:ss.fff}  {source,-6}  {verb,-7}  {label}{(ok ? "" : queued ? "   (link waking up: will send)" : "   (not sent: no link)")}");
                while (_recent.Count > 30) _recent.RemoveLast();
            }
            Raise();
            return ok;
        }

        // ================= deck plugin server (localhost) =================

        private async Task DeckServerLoop()
        {
            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, AppInfo.DeckPort);
                listener.Start();
            }
            catch (Exception ex)
            {
                Log.Write("Deck port unavailable: " + ex.Message);
                return;
            }

            using (_cts.Token.Register(() => { try { listener.Stop(); } catch { } }))
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient tcp;
                    try { tcp = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                    catch { if (_cts.IsCancellationRequested) return; continue; }
                    _ = Task.Run(() => HandleDeck(new LineConnection(tcp)));
                }
            }
        }

        private async Task HandleDeck(LineConnection deck)
        {
            lock (_decksLock) _decks.Add(deck);
            Raise();
            SendPresets(deck);
            SendLayout(deck);
            deck.Send(JsonSerializer.Serialize(new { type = "link", connected = State == LinkState.Connected, hostName = HostName }));
            if (_lastStateLine != null) deck.Send(_lastStateLine);

            while (!_cts.IsCancellationRequested && !deck.IsClosed)
            {
                var line = await deck.ReadLineAsync(TimeSpan.FromMinutes(10), _cts.Token).ConfigureAwait(false);
                if (line == null) break;
                var type = LineConnection.TypeOf(line, out var doc);
                using (doc)
                {
                    if (type == "press" || type == "down" || type == "up")
                    {
                        var action = LineConnection.Str(doc, "action");
                        if (!string.IsNullOrEmpty(action)) SendInput(type, action, "deck");
                    }
                    else if (type == "touch")
                    {
                        // What the deck's touch screen reported (for the Recent presses list).
                        var key = LineConnection.Str(doc, "key") ?? "";
                        var ev = LineConnection.Str(doc, "ev") ?? "";
                        var label = Catalog.Find(key)?.Label ?? key;
                        lock (_recent)
                        {
                            _recent.AddFirst($"{DateTime.Now:HH:mm:ss.fff}  {"touch",-6}  {ev,-7}  {label}");
                            while (_recent.Count > 30) _recent.RemoveLast();
                        }
                        Raise();
                    }
                    else if (type == "preset")
                    {
                        Presets.Trigger(LineConnection.Str(doc, "id"));
                    }
                    else if (type == "dial")
                    {
                        var diff = doc.RootElement.TryGetProperty("diff", out var d) && d.TryGetInt32(out var di) ? di : 0;
                        var id = LineConnection.Str(doc, "id");
                        if (Services.PcExtras.HandleDial(id, diff)) PushPcStatusSoon();
                        else Presets.Turn(id, diff);
                    }
                    else if (type == "dial_press")
                    {
                        var id = LineConnection.Str(doc, "id");
                        if (Services.PcExtras.HandleDialPress(id)) PushPcStatusSoon();
                        else Presets.DialPress(id);
                    }
                }
            }

            lock (_decksLock) _decks.Remove(deck);
            Raise();
        }

        private void SendLayout(LineConnection deck)
        {
            var s = Settings.Current;
            // The chosen layout, then every preset marked "show on deck" (keys as "preset:<id>").
            var actions = Catalog.ActionsForCurrentLayout().ToList();
            actions.AddRange(s.Presets.Where(p => !p.IsDial && p.ShowOnDeck).Select(p => "preset:" + p.Id));
            var dialList = s.Presets.Where(p => p.IsDial && p.ShowOnDeck).Select(p => p.Id).ToList();
            if (s.ShowPcDials)
            {
                if (!string.IsNullOrEmpty(s.VolumeApp)) dialList.Insert(0, "pc:app_volume");
                dialList.Insert(string.IsNullOrEmpty(s.VolumeApp) ? 0 : 1, "pc:sys_volume");
            }
            var dials = dialList.ToArray();
            deck.Send(JsonSerializer.Serialize(new
            {
                type = "layout",
                layout = s.Layout,
                deck = s.DeckBrand,
                model = s.DeckModel,
                actions = actions.ToArray(),
                dials,
            }));
        }

        private string PresetsJson()
        {
            var items = Settings.Current.Presets.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                kind = p.Kind,
                slot = p.Slot,
                repeat = p.Repeat,
                running = Presets.IsRunning(p.Id),
            }).ToArray();
            return JsonSerializer.Serialize(new { type = "presets", items });
        }

        private void SendPresets(LineConnection deck)
        {
            deck.Send(PresetsJson());
            deck.Send(PcStatusJson());
        }

        // ---- deck PC extras status (shown on the volume dial) ----

        private string PcStatusJson()
        {
            var app = Settings.Current.VolumeApp;
            var vol = Services.PcExtras.GetAppVolume(app);
            return JsonSerializer.Serialize(new { type = "pc", appName = app, appVolume = vol ?? -1 });
        }

        private int _pcPushQueued;

        /// <summary>Tell the deck the new app volume shortly after a change (merged).</summary>
        public void PushPcStatusSoon()
        {
            if (Interlocked.Exchange(ref _pcPushQueued, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                await Task.Delay(150).ConfigureAwait(false);
                Interlocked.Exchange(ref _pcPushQueued, 0);
                BroadcastToDecks(PcStatusJson());
            });
        }

        private void BroadcastPresets() => BroadcastToDecks(PresetsJson());

        /// <summary>Call after the user changes layout or presets so the deck plugin rebuilds its keys.</summary>
        public void PushLayout()
        {
            LineConnection[] decks;
            lock (_decksLock) decks = _decks.ToArray();
            foreach (var d in decks) { SendPresets(d); SendLayout(d); }
        }

        private void BroadcastToDecks(string line)
        {
            LineConnection[] decks;
            lock (_decksLock) decks = _decks.ToArray();
            foreach (var d in decks) d.Send(line);
        }
    }
}
