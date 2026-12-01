using System;
using System.ComponentModel;
using System.Diagnostics;

namespace HaulDeck.Services
{
    /// <summary>
    /// Windows Firewall often blocks the first connection between the two PCs, especially
    /// when the network is set to "Public". This adds one inbound rule for HaulDeck.exe
    /// (covers both the TCP link and UDP discovery). Needs one admin prompt.
    /// </summary>
    public static class Firewall
    {
        private const string RuleName = "HaulDeck";

        public static bool RuleExists()
        {
            try
            {
                // "verbose" is required: without it netsh doesn't print the program path.
                var psi = new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{RuleName}\" verbose")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode != 0) return false;
                // Accept the rule if it points at this exe (netsh may print the path in different casing).
                return output.IndexOf(AppInfo.ExePath, StringComparison.OrdinalIgnoreCase) >= 0
                    || output.IndexOf(System.IO.Path.GetFileName(AppInfo.ExePath), StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Shows the Windows admin prompt and adds the rule. Returns false if cancelled or failed.</summary>
        public static bool AddRule()
        {
            var exe = AppInfo.ExePath;
            var cmd =
                $"netsh advfirewall firewall delete rule name=\"{RuleName}\" >nul 2>&1 & " +
                $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=private,public,domain";
            try
            {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmd)
                {
                    UseShellExecute = true,
                    Verb = "runas",                 // admin prompt
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                p?.WaitForExit(15000);
                return RuleExists();
            }
            catch (Win32Exception)
            {
                return false;                       // user said No to the prompt
            }
            catch (Exception ex)
            {
                Log.Write("Firewall rule failed: " + ex.Message);
                return false;
            }
        }
    }
}
