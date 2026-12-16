using System;
using System.Runtime.InteropServices;

namespace NetTally
{
    /// <summary>
    /// Sets per-monitor DPI awareness in code. The DLL build has no win32 manifest of its own
    /// (it is hosted inside powershell.exe), so this replaces the app.manifest setting used by
    /// the old exe build. MainForm still does its own pixel scaling from the live DPI value.
    /// </summary>
    internal static class DpiAwareness
    {
        private static readonly IntPtr PerMonitorAwareV2 = new IntPtr(-4);

        public static void Enable()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(PerMonitorAwareV2))
                {
                    // Older Windows builds: fall back to the Windows 8.1 API.
                    SetProcessDpiAwareness(2 /* PROCESS_PER_MONITOR_DPI_AWARE */);
                }
            }
            catch (EntryPointNotFoundException)
            {
                try { SetProcessDpiAwareness(2); }
                catch (Exception) { /* best effort only; the UI still works, just unscaled */ }
            }
            catch (DllNotFoundException)
            {
                // Not expected on Windows, but never let DPI setup crash the app.
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);
    }
}
