using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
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

    /// <summary>Finds HaulDeck hosts on the local network with a UDP broadcast.</summary>
    public static class Discovery
    {
        public const string Probe = "HAULDECK_DISCOVER_V1";

        public static async Task<List<FoundHost>> FindHostsAsync(TimeSpan listenFor)
        {
            var found = new Dictionary<string, FoundHost>();
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            var probe = Encoding.UTF8.GetBytes(Probe);

            // Global broadcast plus each adapter's own subnet broadcast (some routers drop one or the other).
            var targets = new List<IPAddress> { IPAddress.Broadcast };
            targets.AddRange(SubnetBroadcasts());
            foreach (var t in targets.Distinct())
            {
                try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(t, AppInfo.DiscoveryPort)).ConfigureAwait(false); }
                catch { }
            }

            using var cts = new CancellationTokenSource(listenFor);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var msg = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(msg.Buffer));
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("type", out var t) || t.GetString() != "hauldeck_host") continue;
                    var host = new FoundHost
                    {
                        HostId = root.TryGetProperty("hostId", out var id) ? id.GetString() : "",
                        Name = root.TryGetProperty("name", out var n) ? n.GetString() : msg.RemoteEndPoint.Address.ToString(),
                        Address = msg.RemoteEndPoint.Address.ToString(),
                        Port = root.TryGetProperty("port", out var p) ? p.GetInt32() : AppInfo.LanPort,
                        Game = root.TryGetProperty("game", out var g) ? g.GetString() : "",
                        Version = root.TryGetProperty("version", out var v) ? v.GetString() : "",
                    };
                    found[host.HostId + "|" + host.Address] = host;
                }
                catch (OperationCanceledException) { break; }
                catch { /* ignore junk packets */ }
            }
            return found.Values.OrderBy(h => h.Name).ToList();
        }

        private static IEnumerable<IPAddress> SubnetBroadcasts()
        {
            var list = new List<IPAddress>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        var ip = ua.Address.GetAddressBytes();
                        var mask = ua.IPv4Mask.GetAddressBytes();
                        var bc = new byte[4];
                        for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                        list.Add(new IPAddress(bc));
                    }
                }
            }
            catch { }
            return list;
        }
    }
}
