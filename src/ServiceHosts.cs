using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace NetTally
{
    /// <summary>
    /// Names an svchost.exe process by the Windows services it hosts, for example
    /// "svchost: Delivery Optimization" or "svchost: DNS Client, Network Store Interface +3".
    /// Without this, every Windows service's traffic lands in one "svchost.exe" row.
    ///
    /// The process-id-to-services map comes from the Service Control Manager
    /// (EnumServicesStatusEx) and is rebuilt at most every 30 seconds.
    /// An svchost.exe that hosts no running service keeps the plain "svchost.exe" name.
    /// The real one always hosts services, so a plain row is worth a look.
    /// </summary>
    internal static class ServiceHosts
    {
        private const int MaxNamesShown = 2;
        private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
        private static readonly object Sync = new object();
        private static Dictionary<int, List<string>> _byPid = new Dictionary<int, List<string>>();
        private static DateTime _builtUtc = DateTime.MinValue;

        public static string Describe(int pid)
        {
            List<string> names;
            lock (Sync)
            {
                TimeSpan age = DateTime.UtcNow - _builtUtc;
                // Rebuild when the map is old, or on a miss (a service may have started since),
                // but never more than once every 2 s however many misses arrive.
                if (age >= MaxAge || (!_byPid.ContainsKey(pid) && age >= TimeSpan.FromSeconds(2))) Rebuild();
                if (!_byPid.TryGetValue(pid, out names) || names.Count == 0) return null;
            }

            string label = string.Join(", ", names.GetRange(0, Math.Min(MaxNamesShown, names.Count)).ToArray());
            if (names.Count > MaxNamesShown) label += " +" + (names.Count - MaxNamesShown);
            return "svchost: " + label;
        }

        private static void Rebuild()
        {
            _builtUtc = DateTime.UtcNow;
            Dictionary<int, List<string>> map = new Dictionary<int, List<string>>();

            IntPtr scm = OpenSCManager(null, null, ScManagerEnumerateService);
            if (scm == IntPtr.Zero) return; // keep the previous map
            IntPtr buffer = IntPtr.Zero;
            try
            {
                const int bufferSize = 256 * 1024;
                buffer = Marshal.AllocHGlobal(bufferSize);
                int resume = 0;
                while (true)
                {
                    int needed, returned;
                    bool ok = EnumServicesStatusEx(scm, ScEnumProcessInfo, ServiceWin32, ServiceActive,
                        buffer, bufferSize, out needed, out returned, ref resume, null);
                    int error = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && error != ErrorMoreData) return;

                    // ENUM_SERVICE_STATUS_PROCESSW (x64): two string pointers, then
                    // SERVICE_STATUS_PROCESS (9 DWORDs); dwProcessId is the 8th DWORD.
                    int entrySize = 2 * IntPtr.Size + 9 * 4;
                    entrySize = (entrySize + IntPtr.Size - 1) / IntPtr.Size * IntPtr.Size;
                    for (int i = 0; i < returned; i++)
                    {
                        IntPtr entry = new IntPtr(buffer.ToInt64() + (long)i * entrySize);
                        string display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, IntPtr.Size));
                        int servicePid = Marshal.ReadInt32(entry, 2 * IntPtr.Size + 7 * 4);
                        if (servicePid == 0 || string.IsNullOrEmpty(display)) continue;
                        display = StripSessionSuffix(display);

                        List<string> list;
                        if (!map.TryGetValue(servicePid, out list))
                        {
                            list = new List<string>();
                            map[servicePid] = list;
                        }
                        list.Add(display);
                    }
                    if (ok) break;
                }
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                CloseServiceHandle(scm);
            }

            // Sort so the same set of services always gives the same row name.
            foreach (List<string> list in map.Values) list.Sort(StringComparer.OrdinalIgnoreCase);
            _byPid = map;
        }

        // Per-user services get a suffix like "_32665b" that changes at every sign-in.
        // Keeping it would start a new usage row after each sign-in.
        private static string StripSessionSuffix(string name)
        {
            int underscore = name.LastIndexOf('_');
            if (underscore <= 0 || name.Length - underscore - 1 < 4) return name;
            for (int i = underscore + 1; i < name.Length; i++)
            {
                if (!Uri.IsHexDigit(name[i])) return name;
            }
            return name.Substring(0, underscore);
        }

        private const uint ScManagerEnumerateService = 0x0004;
        private const int ScEnumProcessInfo = 0;
        private const uint ServiceWin32 = 0x00000030;
        private const uint ServiceActive = 0x00000001;
        private const int ErrorMoreData = 234;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenSCManagerW")]
        private static extern IntPtr OpenSCManager(string machineName, string databaseName, uint access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumServicesStatusExW")]
        private static extern bool EnumServicesStatusEx(IntPtr scManager, int infoLevel, uint serviceType, uint serviceState,
            IntPtr services, int bufferSize, out int bytesNeeded, out int servicesReturned, ref int resumeHandle, string groupName);

        [DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);
    }
}
