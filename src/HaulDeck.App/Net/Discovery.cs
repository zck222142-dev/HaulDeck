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
                        var host = ParseReply(msg);
                        if (host != null) lock (gate) found[host.HostId + "|" + host.Address] = host;
                    }
                    catch (OperationCanceledException) { break; }
                    catch { /* ignore junk */ }
                }
            })).ToArray();

            try { await Task.WhenAll(listeners).ConfigureAwait(false); } catch { }
            foreach (var s in sockets) s.Dispose();

            lock (gate) return found.Values.OrderBy(h => h.Name).ToList();
        }

        private static FoundHost ParseReply(UdpReceiveResult msg)
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(msg.Buffer));
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var t) || t.GetString() != "hauldeck_host") return null;
            return new FoundHost
            {
                HostId = root.TryGetProperty("hostId", out var id) ? id.GetString() : "",
                Name = root.TryGetProperty("name", out var n) ? n.GetString() : msg.RemoteEndPoint.Address.ToString(),
                // Use the address the reply actually came from: that path is known to work.
                Address = msg.RemoteEndPoint.Address.ToString(),
                Port = root.TryGetProperty("port", out var p) ? p.GetInt32() : AppInfo.LanPort,
                Game = root.TryGetProperty("game", out var g) ? g.GetString() : "",
                Version = root.TryGetProperty("version", out var v) ? v.GetString() : "",
            };
        }
    }
}
