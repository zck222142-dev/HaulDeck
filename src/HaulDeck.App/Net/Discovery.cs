using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    public sealed class FoundHost
    {
        public string HostId { get; set; }
        public string Name { get; set; }
        public string Address { get; set; }
        public int Port { get; set; }
        public string Game { get; set; }
        public string Version { get; set; }
    }

    /// <summary>
    /// Finds HaulDeck hosts on the local network with UDP broadcasts.
    /// It sends from every network connection in use (Wi-Fi and wired), because
    /// a single broadcast only leaves through one of them. That was the cause of
    /// "not detecting" on PCs with more than one adapter (VPNs, Hyper-V, etc.).
    /// </summary>
    public static class Discovery
    {
        public const string Probe = "HAULDECK_DISCOVER_V1";

        public static async Task<List<FoundHost>> FindHostsAsync(TimeSpan listenFor)
        {
            var found = new Dictionary<string, FoundHost>();
            var gate = new object();
            var probe = Encoding.UTF8.GetBytes(Probe);
            using var cts = new CancellationTokenSource(listenFor);

            var sockets = new List<UdpClient>();
            foreach (var adapter in NetworkAdapters.InUse())
            {
                try
                {
                    var udp = new UdpClient(new IPEndPoint(adapter.Address, 0)) { EnableBroadcast = true };
                    sockets.Add(udp);
                    foreach (var target in new[] { adapter.Broadcast, IPAddress.Broadcast }.Distinct())
                    {
                        try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(target, AppInfo.DiscoveryPort)).ConfigureAwait(false); }
                        catch (Exception ex) { Log.Write($"Probe via {adapter.Label} failed: {ex.Message}"); }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"Can't use {adapter.Label} for discovery: {ex.Message}");
                }
            }

            // Fallback when no adapter could be used directly.
            if (sockets.Count == 0)
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
                sockets.Add(udp);
                try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, AppInfo.DiscoveryPort)).ConfigureAwait(false); } catch { }
            }

            var listeners = sockets.Select(udp => Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        var msg = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                        var host = ParseReply(Encoding.UTF8.GetString(msg.Buffer), msg.RemoteEndPoint.Address.ToString());
                        if (host != null) lock (gate) found[host.HostId + "|" + host.Address] = host;
                    }
                    catch (OperationCanceledException) { break; }
                    catch { /* ignore junk */ }
                }
            })).ToList();

            // Plan B, at the same time: knock on port 47800 of every address in the local network.
            // Many routers (mesh Wi-Fi especially) silently drop broadcasts but pass normal traffic.
            foreach (var adapter in NetworkAdapters.InUse())
            {
                var a = adapter;
                listeners.Add(Task.Run(async () =>
                {
                    foreach (var host in await ScanAsync(a, cts.Token).ConfigureAwait(false))
                        lock (gate) found.TryAdd(host.HostId + "|" + host.Address, host);
                }));
            }

            try { await Task.WhenAll(listeners).ConfigureAwait(false); } catch { }
            foreach (var s in sockets) s.Dispose();

            lock (gate)
            {
                // Same host seen twice (broadcast + scan) -> keep one per host id.
                return found.Values
                    .GroupBy(h => string.IsNullOrEmpty(h.HostId) ? h.Address : h.HostId)
                    .Select(g => g.First())
                    .OrderBy(h => h.Name)
                    .ToList();
            }
        }

        /// <summary>Tries a quick TCP connection to every address in the adapter's /24 network.</summary>
        private static async Task<List<FoundHost>> ScanAsync(Adapter adapter, CancellationToken ct)
        {
            var result = new List<FoundHost>();
            var gate = new object();
            var own = adapter.Address.GetAddressBytes();
            using var throttle = new SemaphoreSlim(64);

            var tasks = Enumerable.Range(1, 254)
                .Where(i => i != own[3])
                .Select(async i =>
                {
                    var target = new IPAddress(new byte[] { own[0], own[1], own[2], (byte)i });
                    try { await throttle.WaitAsync(ct).ConfigureAwait(false); }
                    catch { return; }
                    try
                    {
                        var host = await ProbeAsync(adapter.Address, target, ct).ConfigureAwait(false);
                        if (host != null) lock (gate) result.Add(host);
                    }
                    finally { throttle.Release(); }
                });

            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
            return result;
        }

        private static async Task<FoundHost> ProbeAsync(IPAddress local, IPAddress target, CancellationToken ct)
        {
            try
            {
                using var tcp = new TcpClient(new IPEndPoint(local, 0));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(700));
                await tcp.ConnectAsync(target, AppInfo.LanPort, timeout.Token).ConfigureAwait(false);

                using var conn = new LineConnection(tcp);
                conn.Send("{\"type\":\"probe\"}");
                var line = await conn.ReadLineAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                return line == null ? null : ParseReply(line, target.ToString());
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Address = where the reply actually came from, since that path is known to work.</summary>
        private static FoundHost ParseReply(string json, string fromAddress)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var t) || t.GetString() != "hauldeck_host") return null;
            return new FoundHost
            {
                HostId = root.TryGetProperty("hostId", out var id) ? id.GetString() : "",
                Name = root.TryGetProperty("name", out var n) ? n.GetString() : fromAddress,
                Address = fromAddress,
                Port = root.TryGetProperty("port", out var p) ? p.GetInt32() : AppInfo.LanPort,
                Game = root.TryGetProperty("game", out var g) ? g.GetString() : "",
                Version = root.TryGetProperty("version", out var v) ? v.GetString() : "",
            };
        }
    }
}
