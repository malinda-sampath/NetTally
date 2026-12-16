using System;
using System.Threading;
using System.Windows.Forms;

namespace NetTally
{
    /// <summary>
    /// Entry point for the DLL build. PowerShell loads this assembly from a byte array
    /// (see run.ps1) and calls Run(args) directly — there is no Main/.exe, so there is
    /// no on-disk native binary for Smart App Control to check.
    /// </summary>
    public static class Program
    {
        public const string AppName = "NetTally";
        private const string MutexName = "Local\\NetTally.SingleInstance";

        [STAThread]
        public static int Run(string[] args)
        {
            bool startInTray = false;
            foreach (string raw in args)
            {
                string arg = raw.ToLowerInvariant();
                if (arg == "--register-startup") return RunGuarded(StartupTask.Register);
                if (arg == "--unregister-startup") return RunGuarded(StartupTask.Unregister);
                if (arg == "--stop") return TrayApp.SignalStop() ? 0 : 1; // 1 = nothing was running
                if (arg == "--tray") startInTray = true;
            }

            DpiAwareness.Enable();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // Already running: ask the running copy to show its window.
                    TrayApp.SignalShowWindow();
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    Application.Run(new TrayApp(!startInTray));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        // Writes the real failure to stderr before returning 1, so run.ps1's caller
        // (install.ps1, with output redirected to a log) can show why, instead of only
        // "Could not register the startup task."
        private static int RunGuarded(Func<bool> action)
        {
            try
            {
                return action() ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
    }
}
