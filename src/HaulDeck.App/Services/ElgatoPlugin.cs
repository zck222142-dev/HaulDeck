using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace HaulDeck.Services
{
    /// <summary>
    /// Elgato Stream Deck: downloads the HaulDeck .streamDeckPlugin made for this version and
    /// opens it. The Stream Deck software then installs it itself (it asks first).
    /// </summary>
    public static class ElgatoPlugin
    {
        public static async Task<DeckPluginBuilder.Result> DownloadAndInstallAsync(Action<string> log)
        {
            try
            {
                if (!DeckDetector.Detect().Any(d => d.BrandId == "elgato"))
                {
                    log("The Elgato Stream Deck software isn't installed on this PC. Install it from elgato.com, then try again.");
                    return DeckPluginBuilder.Result.NeedsLoupedeck;   // "deck software missing"
                }

                var v = AppInfo.Version;
                var dev = v.Major == 0 && v.Minor == 0 && v.Build == 0;
                var baseUrl = $"https://github.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/releases";
                var url = dev ? $"{baseUrl}/latest/download/HaulDeck.streamDeckPlugin"
                              : $"{baseUrl}/download/v{v.ToString(3)}/HaulDeck.streamDeckPlugin";
                log("Downloading the Stream Deck plugin for " + (dev ? "the latest release" : "v" + v.ToString(3)) + "…");

                var folder = Path.Combine(Path.GetTempPath(), "HaulDeck");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "HaulDeck.streamDeckPlugin");

                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("HaulDeck/" + v.ToString(3));
                    using var resp = await http.GetAsync(url);
                    if (!resp.IsSuccessStatusCode)
                    {
                        log($"This release doesn't include the Stream Deck plugin ({(int)resp.StatusCode}).");
                        return DeckPluginBuilder.Result.Failed;
                    }
                    await File.WriteAllBytesAsync(file, await resp.Content.ReadAsByteArrayAsync());
                }

                log("Opening it in the Stream Deck software… say Install when it asks.");
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });

                var s = Settings.Current;
                s.DeckPluginVersion = v.ToString(3);
                s.Save();
                return DeckPluginBuilder.Result.Ok;
            }
            catch (Exception ex)
            {
                log("Error: " + ex.Message);
                Log.Write("Elgato plugin: " + ex);
                return DeckPluginBuilder.Result.Failed;
            }
        }
    }
}
