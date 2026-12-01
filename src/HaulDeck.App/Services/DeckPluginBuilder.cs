using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace HaulDeck.Services
{
    /// <summary>
    /// Builds the HaulDeck deck plugin on this PC and installs it into the Loupedeck software.
    ///
    /// Why on this PC: building a Loupedeck plugin needs Loupedeck's own PluginApi.dll, which
    /// only exists where the Loupedeck app is installed, so GitHub can't build it for us.
    ///
    /// Steps: check .NET SDK → install/update Logitech's plugin tool → download HaulDeck's deck
    /// plugin source for this version → generate an official plugin project with the tool →
    /// drop our code in → build (the tool's project registers the plugin with Loupedeck).
    /// </summary>
    public static class DeckPluginBuilder
    {
        public const string PluginName = "HaulDeck";
        public const string DotnetDownloadUrl = "https://dotnet.microsoft.com/download/dotnet/8.0";

        public enum Result { Ok, OkWithoutHold, NeedsDotnet, NeedsLoupedeck, Failed }

        private static string WorkRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HaulDeck", "deck-plugin");

        private static string ToolPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "logiplugintool.exe");

        /// <summary>
        /// Finds dotnet.exe even if it was installed after HaulDeck started (a running program
        /// keeps the old PATH), by checking the standard install folder and re-reading PATH.
        /// </summary>
        private static string Dotnet
        {
            get
            {
                var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
                if (File.Exists(standard)) return standard;
                var path = (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "") + ";" +
                           (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "");
                foreach (var dir in path.Split(';'))
                {
                    try
                    {
                        var candidate = Path.Combine(dir.Trim(), "dotnet.exe");
                        if (dir.Trim().Length > 0 && File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
                return "dotnet";
            }
        }

        /// <summary>
        /// The easy way: download the deck plugin GitHub built for this HaulDeck version and
        /// install it. No .NET SDK needed. Returns Failed if the release has no deck plugin.
        /// </summary>
        public static async Task<Result> DownloadAndInstallAsync(Action<string> log)
        {
            try
            {
                var deckSoftware = DeckDetector.Detect().Where(d => d.BrandId == "loupedeck" || d.BrandId == "logitech").ToList();
                if (deckSoftware.Count == 0)
                {
                    log("The Loupedeck software isn't installed on this PC. Install it from loupedeck.com, then try again.");
                    return Result.NeedsLoupedeck;
                }

                var v = AppInfo.Version;
                var dev = v.Major == 0 && v.Minor == 0 && v.Build == 0;
                var url = dev
                    ? $"https://github.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/releases/latest/download/{PluginName}.lplug4"
                    : $"https://github.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/releases/download/v{v.ToString(3)}/{PluginName}.lplug4";
                log("Downloading the deck plugin for " + (dev ? "the latest release" : "v" + v.ToString(3)) + "…");

                Directory.CreateDirectory(WorkRoot);
                CleanOldBuilds();
                var work = Path.Combine(WorkRoot, $"build-{DateTime.Now:yyyyMMdd-HHmmss}");
                Directory.CreateDirectory(work);
                var file = Path.Combine(work, PluginName + ".lplug4");

                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("HaulDeck/" + v.ToString(3));
                    using var resp = await http.GetAsync(url);
                    if (!resp.IsSuccessStatusCode)
                    {
                        log($"This release doesn't include a ready-made deck plugin ({(int)resp.StatusCode}).");
                        return Result.Failed;
                    }
                    await File.WriteAllBytesAsync(file, await resp.Content.ReadAsByteArrayAsync());
                }

                var package = Path.Combine(work, "package");
                ZipFile.ExtractToDirectory(file, package);
                if (!File.Exists(Path.Combine(package, "metadata", "LoupedeckPackage.yaml")))
                {
                    log("The downloaded deck plugin looks incomplete.");
                    return Result.Failed;
                }

                log("Installing…");
                if (!InstallFromFolder(package, work, log)) return Result.Failed;

                try { Process.Start(new ProcessStartInfo($"loupedeck://plugin/{PluginName}/reload") { UseShellExecute = true }); } catch { }
                var s = Settings.Current;
                s.DeckPluginVersion = v.ToString(3);
                s.Save();
                log("Done! Drag \"HaulDeck Layout\" onto a key in the Loupedeck app.");
                return Result.Ok;
            }
            catch (Exception ex)
            {
                log("Error: " + ex.Message);
                Log.Write("Deck plugin download: " + ex);
                return Result.Failed;
            }
        }

        public static async Task<Result> BuildAndInstallAsync(Action<string> log)
        {
            try
            {
                // 1. .NET SDK
                log("Checking for the .NET SDK…");
                var sdks = await RunAsync(Dotnet, "--list-sdks", null, _ => { });
                var hasSdk = sdks.ExitCode == 0 && Regex.IsMatch(sdks.Output, @"^(8|9|1\d)\.", RegexOptions.Multiline);
                if (!hasSdk)
                {
                    log("The .NET 8 SDK isn't installed. It's free from Microsoft and only needed to build the deck plugin.");
                    return Result.NeedsDotnet;
                }
                log("  found: " + sdks.Output.Split('\n').Last(l => l.Trim().Length > 0).Trim());

                // 2. Loupedeck / Logi software (provides PluginApi.dll and loads the plugin)
                var deckSoftware = DeckDetector.Detect().Where(d => d.BrandId == "loupedeck" || d.BrandId == "logitech").ToList();
                if (deckSoftware.Count == 0)
                {
                    log("The Loupedeck software isn't installed on this PC. Install it from loupedeck.com, then try again.");
                    return Result.NeedsLoupedeck;
                }
                log("Found " + string.Join(", ", deckSoftware.Select(d => d.Name)) + ".");

                // 3. Logitech's plugin tool
                log("Installing/updating Logitech's plugin tool (LogiPluginTool)…");
                var tool = await RunAsync(Dotnet, "tool update --global LogiPluginTool", null, log);
                if (tool.ExitCode != 0 && !File.Exists(ToolPath))
                {
                    log("Couldn't install LogiPluginTool.");
                    return Result.Failed;
                }

                // 4. Fresh work folder for this build (the old one may still be loaded by Loupedeck)
                Directory.CreateDirectory(WorkRoot);
                CleanOldBuilds();
                var work = Path.Combine(WorkRoot, $"build-{DateTime.Now:yyyyMMdd-HHmmss}");
                Directory.CreateDirectory(work);

                // 5. Source for this exact HaulDeck version
                var sourceDir = await DownloadSourceAsync(work, log);
                if (sourceDir == null) return Result.Failed;

                // 6. Generate the official project
                log("Generating the Loupedeck plugin project…");
                var gen = await RunAsync(ToolPath, $"generate {PluginName}", work, log);
                var project = Path.Combine(work, PluginName + "Plugin");
                if (gen.ExitCode != 0 || !Directory.Exists(project))
                {
                    log("LogiPluginTool couldn't generate the project.");
                    return Result.Failed;
                }

                // 7. Our code in, template examples out
                var src = Path.Combine(project, "src");
                var examples = Path.Combine(src, "Actions");
                if (Directory.Exists(examples)) Directory.Delete(examples, recursive: true);
                var ours = Path.Combine(src, "HaulDeck");
                Directory.CreateDirectory(ours);

                // 8. Build. Optional SDK features are tried first; if one doesn't compile on this
                //    Loupedeck version, only the features of the file that failed are dropped
                //    (least important first), so you always get the most capable working plugin.
                var featuresByFile = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["HaulDeckTruckCommand.cs"] = new List<string> { "HAULDECK_HOLD" },
                    ["HaulDeckLayoutFolder.cs"] = new List<string> { "HAULDECK_FOLDER_REFRESH", "HAULDECK_FOLDER_HOLD", "HAULDECK_FOLDER_DIALS" },
                    ["HaulDeckPresetDial.cs"] = new List<string> { "HAULDECK_DIAL_SLOTS" },
                    ["HaulDeckPresetCommand.cs"] = new List<string> { "HAULDECK_PRESET_TOUCH" },
                    ["HaulDeckVolumeDial.cs"] = new List<string> { "HAULDECK_VOLUME_DIAL" },
                };
                var result = Result.Failed;
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    var features = featuresByFile.Values.SelectMany(f => f).ToArray();
                    CopySource(sourceDir, ours, features);
                    log(attempt == 0 ? "Building the deck plugin…" : "Retrying with: " + (features.Length == 0 ? "basic features" : string.Join(", ", features)) + "…");
                    var build = await RunAsync(Dotnet, "build", project, log);
                    if (build.ExitCode == 0)
                    {
                        result = features.Contains("HAULDECK_HOLD") ? Result.Ok : Result.OkWithoutHold;
                        log("Built with: " + (features.Length == 0 ? "basic features" : string.Join(", ", features)));
                        break;
                    }

                    // Which optional features do the errors sit inside? e.g.
                    // "...\\HaulDeckLayoutFolder.cs(57,9): error CS0115: ..." -> look at line 57.
                    var dropped = false;
                    var realBug = false;
                    foreach (Match m in Regex.Matches(build.Output, @"(HaulDeck\w+\.cs)\((\d+),\d+\): error"))
                    {
                        var file = m.Groups[1].Value;
                        var line = int.Parse(m.Groups[2].Value);
                        var inside = FeaturesAroundLine(Path.Combine(ours, file), line);
                        if (inside.Count == 0) { realBug = true; continue; }
                        foreach (var feature in inside)
                        {
                            foreach (var list in featuresByFile.Values)
                            {
                                if (list.Remove(feature))
                                {
                                    log($"  {file} uses something this Loupedeck version doesn't have: turning off {feature}");
                                    dropped = true;
                                }
                            }
                        }
                    }
                    if (realBug && !dropped)
                    {
                        log("  This is a bug in HaulDeck itself, not a missing Loupedeck feature.");
                        break;
                    }
                    if (!dropped) break;   // error in code that has no optional parts: give up
                }
                if (result == Result.Failed)
                {
                    log("The build failed. Copy this log and send it to the HaulDeck developer.");
                    return Result.Failed;
                }

                // 9. Install it as a real plugin package. The build only leaves a developer
                //    shortcut (.link), which current Loupedeck versions don't load: they expect
                //    the plugin in ...\LogiPluginService\Plugins\HaulDeck.
                var installed = InstallPackage(project, work, log);
                if (!installed)
                {
                    log("Couldn't place the plugin automatically. Use \"+ Install plugin from file\" in Loupedeck's Add-on Manager");
                    log("and pick: " + Path.Combine(work, PluginName + ".lplug4"));
                }

                // 10. Ask Loupedeck to (re)load it
                log("Asking the Loupedeck software to load HaulDeck…");
                try { Process.Start(new ProcessStartInfo($"loupedeck://plugin/{PluginName}/reload") { UseShellExecute = true }); }
                catch { /* older versions: restart the app instead */ }

                var s = Settings.Current;
                s.DeckPluginVersion = AppInfo.Version.ToString(3);
                s.Save();
                log("Done! HaulDeck is in Loupedeck's Add-on Manager. Drag \"HaulDeck Layout\" onto a key.");
                log("If the Loupedeck app didn't reopen by itself, start it from the Start menu.");
                return result;
            }
            catch (Exception ex)
            {
                log("Error: " + ex.Message);
                Log.Write("Deck plugin build: " + ex);
                return Result.Failed;
            }
        }

        private static string PluginsDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Logi", "LogiPluginService", "Plugins");

        /// <summary>
        /// Finds the folder the build's .link file points at, copies it to Plugins\HaulDeck,
        /// removes the .link, and also packs a .lplug4 installer file as a backup.
        /// </summary>
        private static bool InstallPackage(string project, string work, Action<string> log)
        {
            try
            {
                Directory.CreateDirectory(PluginsDir);
                string target = null;
                foreach (var link in Directory.GetFiles(PluginsDir, PluginName + "*.link"))
                {
                    var content = File.ReadAllText(link).Trim().Trim('"').TrimEnd('\\', '/');
                    log($"  build shortcut {Path.GetFileName(link)} -> {content}");
                    if (Directory.Exists(content)) target = content;
                    try { File.Delete(link); } catch { }
                }

                // No .link? Look for the build output ourselves.
                if (target == null)
                {
                    var yaml = Directory.GetFiles(project, "LoupedeckPackage.yaml", SearchOption.AllDirectories)
                        .Where(f => f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (yaml != null) target = Path.GetDirectoryName(Path.GetDirectoryName(yaml));   // .../metadata/LoupedeckPackage.yaml -> package root
                }
                if (target == null)
                {
                    log("  couldn't find the built plugin package.");
                    return false;
                }
                log("  plugin package: " + target);

                // Backup installer file (.lplug4) for "Install plugin from file".
                try
                {
                    var lplug = Path.Combine(work, PluginName + ".lplug4");
                    if (File.Exists(lplug)) File.Delete(lplug);
                    ZipFile.CreateFromDirectory(target, lplug);
                    log("  installer file: " + lplug);
                }
                catch (Exception ex) { log("  (couldn't create the installer file: " + ex.Message + ")"); }

                return InstallFromFolder(target, work, log);
            }
            catch (Exception ex)
            {
                log("  install failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Puts a plugin package folder into Loupedeck's Plugins\\HaulDeck safely: stage, close
        /// Loupedeck, swap with moves (rolling back on failure), reopen Loupedeck.
        /// </summary>
        private static bool InstallFromFolder(string target, string work, Action<string> log)
        {
            try
            {
                Directory.CreateDirectory(PluginsDir);
                    var dest = Path.Combine(PluginsDir, PluginName);
                    // Staging/backup live in the build folder (same drive), not in Loupedeck's Plugins
                    // folder, so Loupedeck never sees a half-copied plugin.
                    var staging = Path.Combine(work, "staged-plugin");
                    var backup = Path.Combine(work, "previous-plugin");

                    // Stage the new copy first; the old one stays untouched until this is complete.
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                    CopyDirectory(target, staging);
                    if (!File.Exists(Path.Combine(staging, "metadata", "LoupedeckPackage.yaml")))
                        log("  warning: the package has no metadata\\LoupedeckPackage.yaml");

                    // Loupedeck keeps the plugin files open, so close it while swapping.
                    var relaunch = StopLoupedeck(log);
                    CleanStrayCopies(log);

                    var swapped = false;
                    for (int attempt = 0; attempt < 20 && !swapped; attempt++)
                    {
                        try
                        {
                            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
                            // Move (not delete) the old copy: a move either fully works or doesn't happen.
                            if (Directory.Exists(dest)) Directory.Move(dest, backup);
                            Directory.Move(staging, dest);
                            swapped = true;
                        }
                        catch
                        {
                            // If the old copy was moved but the new one couldn't go in, put the old one back.
                            if (!Directory.Exists(dest) && Directory.Exists(backup))
                                try { Directory.Move(backup, dest); } catch { }
                            System.Threading.Thread.Sleep(500);
                        }
                    }
                    try { if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true); } catch { }

                    StartLoupedeck(relaunch, log);

                    if (!swapped)
                    {
                        log("  Couldn't replace the old plugin (files still in use). Restart the PC and press Rebuild again.");
                        return false;
                    }
                    log("  installed to " + dest);
                    return true;
            }
            catch (Exception ex)
            {
                log("  install failed: " + ex.Message);
                return false;
            }
        }

        // Loupedeck / Logi processes that can hold plugin files open.
        private static readonly string[] LoupedeckUi = { "LoupedeckConfig", "Loupedeck2", "Loupedeck" };
        private static readonly string[] LoupedeckServices = { "LogiPluginService", "LogiPluginServiceNative" };

        /// <summary>Closes the Loupedeck app and plugin service. Returns the app's path to reopen it.</summary>
        private static string StopLoupedeck(Action<string> log)
        {
            string appPath = null;
            var procs = LoupedeckUi.Concat(LoupedeckServices).SelectMany(n =>
            {
                try { return Process.GetProcessesByName(n); } catch { return new Process[0]; }
            }).ToList();
            if (procs.Count == 0) return null;

            log("  Closing the Loupedeck software while the plugin is replaced…");
            foreach (var p in procs)
            {
                try
                {
                    if (appPath == null && LoupedeckUi.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                        appPath = p.MainModule?.FileName;
                }
                catch { }
                try { p.Kill(entireProcessTree: true); } catch { }
            }
            foreach (var p in procs)
            {
                try { p.WaitForExit(8000); } catch { }
                p.Dispose();
            }
            System.Threading.Thread.Sleep(500);
            // If Loupedeck was closed mid-shortcut, Windows may think Ctrl/Alt/Shift/Win are
            // still held. Send a key-up for each so the keyboard behaves normally.
            ReleaseModifierKeys();
            return appPath;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        public static void ReleaseModifierKeys()
        {
            const uint KEYUP = 0x0002, EXTENDED = 0x0001;
            // LShift, RShift, LCtrl, RCtrl, LAlt, RAlt, LWin, RWin
            byte[] keys = { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C };
            foreach (var vk in keys)
            {
                var ext = vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C ? EXTENDED : 0;
                try { keybd_event(vk, 0, KEYUP | ext, UIntPtr.Zero); } catch { }
            }
        }

        private static void StartLoupedeck(string appPath, Action<string> log)
        {
            if (string.IsNullOrEmpty(appPath) || !File.Exists(appPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(appPath) { UseShellExecute = true });
                log("  Reopened the Loupedeck software.");
            }
            catch (Exception ex) { log("  Please reopen the Loupedeck software (" + ex.Message + ")."); }
        }

        /// <summary>
        /// Copies a folder tree. Uses relative paths: the old string-replace version turned
        /// "...\\Debug\\" + "metadata" into "Plugins\\HaulDeckmetadata" when the source path ended in a slash.
        /// </summary>
        private static void CopyDirectory(string from, string to)
        {
            from = Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            to = Path.GetFullPath(to).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(to);
            foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
        }

        /// <summary>
        /// Clean up anything earlier HaulDeck versions left in Loupedeck's Plugins folder
        /// (wrongly named copies like "HaulDeckmetadata", stray .link files).
        /// </summary>
        private static void CleanStrayCopies(Action<string> log)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(PluginsDir, PluginName + "*"))
                {
                    if (string.Equals(Path.GetFileName(dir), PluginName, StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, recursive: true); log("  removed leftover " + Path.GetFileName(dir)); } catch { }
                }
            }
            catch { }
        }

        private static async Task<string> DownloadSourceAsync(string work, Action<string> log)
        {
            var v = AppInfo.Version;
            var gitRef = v.Major == 0 && v.Minor == 0 && v.Build == 0 ? "heads/main" : $"tags/v{v.ToString(3)}";
            var url = $"https://github.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/archive/refs/{gitRef}.zip";
            log($"Downloading the deck plugin source ({gitRef.Replace("tags/", "").Replace("heads/", "")})…");

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HaulDeck/" + v.ToString(3));
            var zipPath = Path.Combine(work, "source.zip");
            using (var resp = await http.GetAsync(url))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    log($"Couldn't download the source ({(int)resp.StatusCode}).");
                    return null;
                }
                await File.WriteAllBytesAsync(zipPath, await resp.Content.ReadAsByteArrayAsync());
            }

            var extract = Path.Combine(work, "source");
            ZipFile.ExtractToDirectory(zipPath, extract);
            var deckDir = Directory.GetDirectories(extract, "DeckPlugin", SearchOption.AllDirectories)
                .FirstOrDefault(d => Directory.GetFiles(d, "*.cs").Length > 0);
            if (deckDir == null) log("The downloaded source has no deck plugin in it.");
            return deckDir;
        }

        /// <summary>Which "#if FEATURE" blocks surround a given line of a source file.</summary>
        private static List<string> FeaturesAroundLine(string path, int lineNumber)
        {
            var active = new List<string>();
            try
            {
                var lines = File.ReadAllLines(path);
                for (int i = 0; i < Math.Min(lineNumber, lines.Length); i++)
                {
                    var t = lines[i].Trim();
                    if (t.StartsWith("#if ")) active.Add(t.Substring(4).Trim());
                    else if (t.StartsWith("#endif") && active.Count > 0) active.RemoveAt(active.Count - 1);
                }
            }
            catch { }
            return active.Where(f => f.StartsWith("HAULDECK_")).ToList();
        }

        private static void CopySource(string from, string to, string[] features)
        {
            foreach (var f in Directory.GetFiles(to, "*.cs")) File.Delete(f);
            var header = string.Concat(features.Select(f => "#define " + f + "\r\n"));
            foreach (var file in Directory.GetFiles(from, "*.cs"))
                File.WriteAllText(Path.Combine(to, Path.GetFileName(file)), header + File.ReadAllText(file), Encoding.UTF8);
        }

        /// <summary>Keeps the newest build (Loupedeck may have it open) and removes older ones.</summary>
        private static void CleanOldBuilds()
        {
            try
            {
                var old = Directory.GetDirectories(WorkRoot, "build-*").OrderByDescending(d => d).Skip(1);
                foreach (var d in old)
                {
                    try { Directory.Delete(d, recursive: true); } catch { /* in use: leave it */ }
                }
            }
            catch { }
        }

        private sealed class RunResult
        {
            public int ExitCode { get; set; }
            public string Output { get; set; } = "";
        }

        private static async Task<RunResult> RunAsync(string file, string args, string cwd, Action<string> log)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = cwd ?? Environment.CurrentDirectory,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var freshPath = (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "") + ";" +
                            (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "") + ";" +
                            Path.GetDirectoryName(ToolPath);
            psi.Environment["PATH"] = freshPath;
            psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            psi.Environment["DOTNET_NOLOGO"] = "1";

            var output = new StringBuilder();
            try
            {
                using var p = new Process { StartInfo = psi };
                p.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); log("  " + e.Data); } };
                p.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); log("  " + e.Data); } };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                await p.WaitForExitAsync();
                return new RunResult { ExitCode = p.ExitCode, Output = output.ToString() };
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new RunResult { ExitCode = -1, Output = "" };   // program not found
            }
        }
    }
}
