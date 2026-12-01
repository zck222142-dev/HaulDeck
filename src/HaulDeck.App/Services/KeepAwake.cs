using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace HaulDeck.Services
{
    /// <summary>
    /// Stops Windows from slowing HaulDeck down when it sits in the background or is minimized
    /// (Windows "power throttling" / efficiency mode, common on laptops and handhelds), and keeps
    /// the PC from going to sleep while you're driving.
    /// </summary>
    public static class KeepAwake
    {
        private static volatile bool _driving;
        private static Thread _thread;

        /// <summary>Call once at startup.</summary>
        public static void Start()
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            OptOutOfPowerThrottling();
            try { timeBeginPeriod(1); } catch { }   // keep timers precise even in the background

            _thread = new Thread(Loop) { IsBackground = true, Name = "HaulDeck keep-awake", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        /// <summary>True while the game is running and linked: the PC won't go to sleep.</summary>
        public static bool Driving
        {
            get => _driving;
            set => _driving = value;
        }

        private static void Loop()
        {
            var wasDriving = false;
            while (true)
            {
                var driving = _driving;
                try
                {
                    if (driving) SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
                    else if (wasDriving) SetThreadExecutionState(ES_CONTINUOUS);   // allow sleep again
                }
                catch { }
                wasDriving = driving;
                Thread.Sleep(5000);
            }
        }

        private static void OptOutOfPowerThrottling()
        {
            try
            {
                var state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                    StateMask = 0,   // 0 = never throttle
                };
                SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            }
            catch { /* older Windows: nothing to turn off */ }
        }

        // ---- Win32 ----
        private const int ProcessPowerThrottling = 4;
        private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
        private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int size);
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    }
}
