using System;
using System.IO;
using System.Reflection;

namespace HaulDeck
{
    public static class AppInfo
    {
        public const string RepoOwner = "zck222142-dev";
        public const string RepoName = "HaulDeck";
        public const string ReleaseAssetName = "HaulDeck.exe";

        // Network ports
        public const int LanPort = 47800;        // Host <-> Client (TCP)
        public const int GamePluginPort = 47801; // Host app <-> game plugin (localhost)
        public const int DiscoveryPort = 47802;  // LAN discovery (UDP)
        public const int DeckPort = 47803;       // Client app <-> deck plugin (localhost)

        public static Version Version
        {
            get
            {
                var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
            }
        }

        public static string VersionText => Version.Major == 0 && Version.Minor == 0 && Version.Build == 0
            ? "dev build"
            : "v" + Version.ToString(3);

        public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "HaulDeck.exe");

        public static string DataDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HaulDeck");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string InstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HaulDeck");

        public static string InstalledExePath => Path.Combine(InstallDir, "HaulDeck.exe");

        public static bool IsInstalled =>
            string.Equals(Path.GetFullPath(ExePath), Path.GetFullPath(InstalledExePath), StringComparison.OrdinalIgnoreCase);
    }

    public static class Log
    {
        private static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                    File.AppendAllText(Path.Combine(AppInfo.DataDir, "hauldeck.log"),
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
