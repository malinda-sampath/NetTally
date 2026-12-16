using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NetTally
{
    /// <summary>Maps a process id to its executable name, with a short-lived cache.</summary>
    internal static class ProcessNames
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
        private static readonly Dictionary<int, Entry> Cache = new Dictionary<int, Entry>();
        private static readonly object Sync = new object();

        private sealed class Entry
        {
            public string Name;
            public DateTime ResolvedUtc;
        }

        public static string Get(int pid)
        {
            if (pid == 0) return "System Idle";
            if (pid == 4) return "System";
            if (pid < 0) return "Unknown";

            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                Entry entry;
                if (Cache.TryGetValue(pid, out entry) && now - entry.ResolvedUtc < MaxAge) return entry.Name;

                // Re-resolve after MaxAge because Windows reuses process ids.
                string name = Query(pid);
                if (name != null && string.Equals(name, "svchost.exe", StringComparison.OrdinalIgnoreCase))
                    name = ServiceHosts.Describe(pid) ?? name;
                if (name == null) name = entry != null ? entry.Name : "Unknown";

                if (Cache.Count > 4096) Cache.Clear();
                Entry fresh = new Entry();
                fresh.Name = name;
                fresh.ResolvedUtc = now;
                Cache[pid] = fresh;
                return name;
            }
        }

        private static string Query(int pid)
        {
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                StringBuilder path = new StringBuilder(1024);
                int size = path.Capacity;
                if (!QueryFullProcessImageName(handle, 0, path, ref size)) return null;
                return Path.GetFileName(path.ToString());
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
