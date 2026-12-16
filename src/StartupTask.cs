using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace NetTally
{
    /// <summary>
    /// Starts NetTally at logon through Task Scheduler with highest privileges,
    /// so it can open the network trace without a UAC prompt every boot.
    ///
    /// NetTally runs as a DLL loaded into powershell.exe's memory by run.ps1 (see run.ps1 and
    /// README "How it runs"), not as its own .exe, so there is no Application.ExecutablePath to
    /// read here. run.ps1 records its own install folder in NETTALLY_ROOT before it loads the
    /// DLL; the scheduled task re-runs that same script, hidden, through conhost.exe --headless.
    /// </summary>
    internal static class StartupTask
    {
        private const string TaskName = "NetTally";

        public static bool IsRegistered()
        {
            return RunSchtasks("/Query /TN \"" + TaskName + "\"") == 0;
        }

        public static bool Register()
        {
            string root = Environment.GetEnvironmentVariable("NETTALLY_ROOT");
            if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "run.ps1")))
                throw new InvalidOperationException("NETTALLY_ROOT is not set to NetTally's install folder; run.ps1 must set it before loading this DLL.");

            string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell\\v1.0\\powershell.exe");
            string script = Path.Combine(root, "run.ps1");

            // conhost.exe --headless runs the child with no console window at all (not even a
            // flash), which plain -WindowStyle Hidden does not fully guarantee.
            string arguments = "--headless \"" + powershell + "\" -NoProfile -NonInteractive -ExecutionPolicy Bypass "
                + "-File \"" + script + "\" -Tray";

            string user = WindowsIdentity.GetCurrent().Name;
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>NetTally: per-app network data usage tracker</Description></RegistrationInfo>\r\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Escape(user) + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + Escape(conhost) + "</Command><Arguments>" + Escape(arguments) + "</Arguments>" +
                "<WorkingDirectory>" + Escape(root) + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";

            string file = Path.Combine(Path.GetTempPath(), "NetTally-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                string output;
                int exitCode = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F", out output);
                if (exitCode != 0)
                    throw new InvalidOperationException("schtasks /Create failed (exit code " + exitCode + "): " + output.Trim());
                return true;
            }
            finally
            {
                try { File.Delete(file); } catch (Exception) { }
            }
        }

        public static bool Unregister()
        {
            string output;
            return RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out output) == 0;
        }

        private static string Escape(string value)
        {
            return SecurityElement.Escape(value);
        }

        private static int RunSchtasks(string arguments)
        {
            string output;
            return RunSchtasks(arguments, out output);
        }

        private static int RunSchtasks(string arguments, out string output)
        {
            ProcessStartInfo info = new ProcessStartInfo("schtasks.exe", arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            using (Process process = Process.Start(info))
            {
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                output = (stdout + " " + stderr).Trim();
                return process.ExitCode;
            }
        }
    }
}
