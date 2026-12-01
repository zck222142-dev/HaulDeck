using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace HaulDeck.Services
{
    /// <summary>
    /// Deck controls for the deck PC itself (not the truck): the volume of one app (for example
    /// music playing in a browser), system volume and media keys. Uses Windows' own audio API,
    /// so it works with any app or browser.
    /// </summary>
    public static class PcExtras
    {
        // ---------------- media keys (work with any browser / media app) ----------------

        private const byte VK_VOLUME_MUTE = 0xAD, VK_VOLUME_DOWN = 0xAE, VK_VOLUME_UP = 0xAF;
        private const byte VK_MEDIA_NEXT = 0xB0, VK_MEDIA_PREV = 0xB1, VK_MEDIA_PLAY_PAUSE = 0xB3;

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private static void Key(byte vk)
        {
            const uint EXTENDED = 0x1, KEYUP = 0x2;
            keybd_event(vk, 0, EXTENDED, UIntPtr.Zero);
            keybd_event(vk, 0, EXTENDED | KEYUP, UIntPtr.Zero);
        }

        /// <summary>Handles a pc_* key action. Returns false if it isn't one.</summary>
        public static bool HandleKey(string action)
        {
            switch (action)
            {
                case "pc_play_pause": Key(VK_MEDIA_PLAY_PAUSE); return true;
                case "pc_next": Key(VK_MEDIA_NEXT); return true;
                case "pc_prev": Key(VK_MEDIA_PREV); return true;
                case "pc_sys_mute": Key(VK_VOLUME_MUTE); return true;
                case "pc_sys_vol_up": Key(VK_VOLUME_UP); return true;
                case "pc_sys_vol_down": Key(VK_VOLUME_DOWN); return true;
                case "pc_app_mute": ToggleAppMute(Settings.Current.VolumeApp); return true;
                case "pc_app_vol_up": ChangeAppVolume(Settings.Current.VolumeApp, +5); return true;
                case "pc_app_vol_down": ChangeAppVolume(Settings.Current.VolumeApp, -5); return true;
            }
            return action != null && action.StartsWith("pc_");
        }

        /// <summary>Handles a built-in dial ("pc:app_volume" / "pc:sys_volume"). Returns false if it isn't one.</summary>
        public static bool HandleDial(string id, int diff)
        {
            if (id == "pc:app_volume") { ChangeAppVolume(Settings.Current.VolumeApp, diff * 2); return true; }
            if (id == "pc:sys_volume")
            {
                var steps = Math.Min(Math.Abs(diff), 10);
                for (int i = 0; i < steps; i++) Key(diff > 0 ? VK_VOLUME_UP : VK_VOLUME_DOWN);
                return true;
            }
            return false;
        }

        public static bool HandleDialPress(string id)
        {
            if (id == "pc:app_volume") { ToggleAppMute(Settings.Current.VolumeApp); return true; }
            if (id == "pc:sys_volume") { Key(VK_VOLUME_MUTE); return true; }
            return false;
        }

        // ---------------- per-app volume ----------------

        public sealed class AudioApp
        {
            public string ProcessName { get; set; }
            public string DisplayName { get; set; }
            public int Volume { get; set; }      // 0-100
            public bool Muted { get; set; }
        }

        /// <summary>Apps that currently have an audio session (playing or recently played).</summary>
        public static List<AudioApp> ListApps()
        {
            var result = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);
            ForEachSession((name, display, vol) =>
            {
                if (result.ContainsKey(name)) return;
                vol.GetMasterVolume(out var level);
                vol.GetMute(out var muted);
                result[name] = new AudioApp { ProcessName = name, DisplayName = display, Volume = (int)Math.Round(level * 100), Muted = muted };
            });
            return result.Values.OrderBy(a => a.DisplayName).ToList();
        }

        public static int? GetAppVolume(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return null;
            int? found = null;
            ForEachSession((name, _, vol) =>
            {
                if (found != null || !string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)) return;
                vol.GetMasterVolume(out var level);
                found = (int)Math.Round(level * 100);
            });
            return found;
        }

        public static void ChangeAppVolume(string processName, int deltaPercent)
        {
            if (string.IsNullOrEmpty(processName)) return;
            var ctx = Guid.Empty;
            ForEachSession((name, _, vol) =>
            {
                if (!string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)) return;
                vol.GetMasterVolume(out var level);
                var next = Math.Clamp(level + deltaPercent / 100f, 0f, 1f);
                vol.SetMasterVolume(next, ref ctx);
                if (next > 0) vol.SetMute(false, ref ctx);
            });
        }

        public static void ToggleAppMute(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return;
            var ctx = Guid.Empty;
            bool? target = null;
            ForEachSession((name, _, vol) =>
            {
                if (!string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)) return;
                vol.GetMute(out var muted);
                if (target == null) target = !muted;   // all of the app's sessions follow the first one
                vol.SetMute(target.Value, ref ctx);
            });
        }

        /// <summary>Walks every audio session on the default output device.</summary>
        private static void ForEachSession(Action<string, string, ISimpleAudioVolume> visit)
        {
            IMMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var managerObj);
                var manager = (IAudioSessionManager2)managerObj;
                manager.GetSessionEnumerator(out var sessions);
                sessions.GetCount(out var count);
                for (int i = 0; i < count; i++)
                {
                    sessions.GetSession(i, out var control);
                    if (control is not IAudioSessionControl2 control2) continue;
                    control2.GetProcessId(out var pid);
                    if (pid == 0) continue;   // "System Sounds"
                    string name, display;
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        name = proc.ProcessName;
                        display = string.IsNullOrWhiteSpace(proc.MainWindowTitle) ? name : FriendlyName(proc);
                    }
                    catch { continue; }   // process already gone
                    if (control is ISimpleAudioVolume volume) visit(name, display, volume);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Audio sessions: " + ex.Message);
            }
        }

        private static string FriendlyName(Process p)
        {
            try
            {
                var desc = p.MainModule?.FileVersionInfo?.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) return desc;
            }
            catch { }
            return p.ProcessName;
        }

        // ---------------- Core Audio COM interop ----------------

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object anInterface);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr sessionControl);
            void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr audioVolume);
            void GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            void GetCount(out int sessionCount);
            void GetSession(int sessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            // IAudioSessionControl
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr value, IntPtr eventContext);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr value, IntPtr eventContext);
            void GetGroupingParam(out Guid groupingParam);
            void SetGroupingParam(IntPtr overrideValue, IntPtr eventContext);
            void RegisterAudioSessionNotification(IntPtr newNotifications);
            void UnregisterAudioSessionNotification(IntPtr newNotifications);
            // IAudioSessionControl2
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            void GetProcessId(out uint processId);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            void SetMasterVolume(float level, ref Guid eventContext);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
