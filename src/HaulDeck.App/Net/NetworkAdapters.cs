using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HaulDeck.Net
{
    public sealed class Adapter
    {
        public string Id { get; set; }
        public string Name { get; set; }          // e.g. "Wi-Fi", "Ethernet"
        public string Kind { get; set; }          // "Wi-Fi", "Wired", "Other"
        public IPAddress Address { get; set; }
        public IPAddress Broadcast { get; set; }

        public string Label => $"{Kind}: {Name} ({Address})";
    }

    /// <summary>
    /// Lists this PC's network connections so the user can pick Wi-Fi or wired,
    /// and gives the rest of HaulDeck the address to use.
    /// </summary>
    public static class NetworkAdapters
    {
        public static List<Adapter> List()
        {
            var list = new List<Adapter>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    var kind = Classify(nic);

                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        if (ua.Address.ToString().StartsWith("169.254.")) continue;   // no DHCP address = not really connected

                        var ip = ua.Address.GetAddressBytes();
                        var mask = ua.IPv4Mask.GetAddressBytes();
                        var bc = new byte[4];
                        for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);

                        list.Add(new Adapter
                        {
                            Id = nic.Id,
                            Name = nic.Name,
                            Kind = LooksVirtual(nic) ? "Virtual" : kind,
                            Address = ua.Address,
                            Broadcast = new IPAddress(bc),
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Adapter list failed: " + ex.Message);
            }

            // Real Wi-Fi/wired first, virtual (VPN, Hyper-V, WSL, VirtualBox) last.
            return list.OrderBy(a => a.Kind == "Virtual" ? 2 : a.Kind == "Other" ? 1 : 0).ThenBy(a => a.Kind).ToList();
        }

        private static string Classify(NetworkInterface nic)
        {
            var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || text.Contains("wi-fi") || text.Contains("wifi") || text.Contains("wireless") || text.Contains("wlan"))
                return "Wi-Fi";
            switch (nic.NetworkInterfaceType)
            {
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.GigabitEthernet:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.FastEthernetFx:
                case NetworkInterfaceType.Ethernet3Megabit:
                    return "Wired";
            }
            // USB/Thunderbolt docks and some drivers report odd types but are still cable connections.
            if (text.Contains("ethernet") || text.Contains("lan") || text.Contains("gbe") || text.Contains("realtek") || text.Contains("intel(r) i2"))
                return "Wired";
            return "Other";
        }

        private static bool LooksVirtual(NetworkInterface nic)
        {
            var d = (nic.Description + " " + nic.Name).ToLowerInvariant();
            return d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vethernet") || d.Contains("vmware") ||
                   d.Contains("virtualbox") || d.Contains("wsl") || d.Contains("vpn") || d.Contains("tap-") ||
                   d.Contains("wireguard") || d.Contains("tailscale") || d.Contains("zerotier") || d.Contains("hamachi");
        }

        /// <summary>The adapter picked in settings, or null for Automatic (or if it's gone).</summary>
        public static Adapter Selected()
        {
            var id = Settings.Current.NetworkAdapterId;
            if (string.IsNullOrEmpty(id)) return null;
            return List().FirstOrDefault(a => a.Id == id);
        }

        /// <summary>Adapters to use: the selected one, or every real one when Automatic.</summary>
        public static List<Adapter> InUse()
        {
            var selected = Selected();
            if (selected != null) return new List<Adapter> { selected };
            var all = List();
            var real = all.Where(a => a.Kind != "Virtual").ToList();
            return real.Count > 0 ? real : all;
        }
    }
}
