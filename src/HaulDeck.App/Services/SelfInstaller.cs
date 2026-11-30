using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace HaulDeck.Services
{
    /// <summary>
    /// The downloaded HaulDeck.exe is its own installer: it copies itself to
    /// %LOCALAPPDATA%\Programs\HaulDeck (no admin needed), adds Start menu and
    /// desktop shortcuts, then relaunches from there.
    /// </summary>
    public static class SelfInstaller
    {
        public static bool SkippedThisRun { get; set; }

        public static bool UserDeclinedInstall
        {
            get => File.Exists(Path.Combine(AppInfo.DataDir, "no-install.flag"));
            set
            {
                var flag = Path.Combine(AppInfo.DataDir, "no-install.flag");
                try { if (value) File.WriteAllText(flag, "1"); else if (File.Exists(flag)) File.Delete(flag); } catch { }
            }
        }

        /// <summary>Installs and starts the installed copy. Returns false (with a reason) on failure.</summary>
        public static bool InstallAndRelaunch(bool desktopShortcut, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(AppInfo.InstallDir);
                File.Copy(AppInfo.ExePath, AppInfo.InstalledExePath, overwrite: true);

                var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "HaulDeck.lnk");
                CreateShortcut(startMenu, AppInfo.InstalledExePath);
                if (desktopShortcut)
                {
                    var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "HaulDeck.lnk");
                    CreateShortcut(desktop, AppInfo.InstalledExePath);
                }

                RegisterUninstall();
                Process.Start(new ProcessStartInfo(AppInfo.InstalledExePath) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Install failed: " + ex);
                error = ex.Message;
                return false;
            }
        }

        private static void CreateShortcut(string lnkPath, string target)
        {
            // WScript.Shell through COM late binding: no extra references needed.
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic link = shell.CreateShortcut(lnkPath);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Description = "HaulDeck";
            link.IconLocation = target + ",0";
            link.Save();
        }

        /// <summary>Adds HaulDeck to Settings &gt; Apps so it can be removed like any other app.</summary>
        private static void RegisterUninstall()
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HaulDeck");
                key.SetValue("DisplayName", "HaulDeck");
                key.SetValue("DisplayVersion", AppInfo.Version.ToString(3));
                key.SetValue("Publisher", "HaulDeck");
                key.SetValue("DisplayIcon", AppInfo.InstalledExePath);
                key.SetValue("InstallLocation", AppInfo.InstallDir);
                key.SetValue("UninstallString", $"\"{AppInfo.InstalledExePath}\" --uninstall");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                Log.Write("Uninstall registration failed: " + ex.Message);
            }
        }

        /// <summary>Called with --uninstall from Settings &gt; Apps.</summary>
        public static void Uninstall()
        {
            try { Autostart.Set(false); } catch { }
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "HaulDeck.lnk")); } catch { }
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "HaulDeck.lnk")); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HaulDeck", false); } catch { }

            // The exe can't delete itself while running: a helper removes the folder after we exit.
            var script = Path.Combine(Path.GetTempPath(), "HaulDeck_uninstall.cmd");
            File.WriteAllText(script,
                "@echo off\r\n" +
                "timeout /t 2 /nobreak >nul\r\n" +
                $"rmdir /S /Q \"{AppInfo.InstallDir}\"\r\n" +
                "del \"%~f0\" >nul 2>&1\r\n");
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
        }
    }

    /// <summary>"Start with Windows" via the per-user Run key.</summary>
    public static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static void Set(bool enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue("HaulDeck", $"\"{AppInfo.ExePath}\" --minimized");
            else key.DeleteValue("HaulDeck", false);
        }
    }
}
