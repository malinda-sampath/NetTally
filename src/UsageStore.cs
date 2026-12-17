using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace NetTally
{
    internal sealed class Usage
    {
        public long Down;
        public long Up;

        public long Total { get { return Down + Up; } }

        public void Add(Usage other)
        {
            Down += other.Down;
            Up += other.Up;
        }
    }

    /// <summary>
    /// Daily per-app totals, kept in memory and saved as one tab-separated file per month:
    /// %LOCALAPPDATA%\NetTally\usage-YYYY-MM.tsv with lines "day, app, downBytes, upBytes".
    /// Used from the UI thread only.
    /// </summary>
    internal sealed class UsageStore
    {
        private const string FilePrefix = "usage-";
        private const string FileSuffix = ".tsv";

        private readonly string _directory;
        private readonly Dictionary<string, MonthData> _months = new Dictionary<string, MonthData>();

        private sealed class MonthData
        {
            public readonly Dictionary<string, Dictionary<string, Usage>> Days =
                new Dictionary<string, Dictionary<string, Usage>>();
            public bool Dirty;
        }

        public UsageStore(string directory)
        {
            _directory = directory;
            Directory.CreateDirectory(directory);
        }

        public static string DayKey(DateTime date) { return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        public static string MonthKey(DateTime date) { return date.ToString("yyyy-MM", CultureInfo.InvariantCulture); }

        public void Add(DateTime when, Dictionary<string, Usage> batch)
        {
            if (batch.Count == 0) return;
            MonthData month = GetMonth(MonthKey(when));
            string dayKey = DayKey(when);
            Dictionary<string, Usage> day;
            if (!month.Days.TryGetValue(dayKey, out day))
            {
                day = new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
                month.Days[dayKey] = day;
            }
            foreach (KeyValuePair<string, Usage> pair in batch)
            {
                Usage total;
                if (!day.TryGetValue(pair.Key, out total))
                {
                    total = new Usage();
                    day[pair.Key] = total;
                }
                total.Add(pair.Value);
            }
            month.Dirty = true;
        }

        /// <summary>Per-app totals for one day.</summary>
        public Dictionary<string, Usage> ByAppForDay(DateTime date)
        {
            Dictionary<string, Usage> result = new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Usage> day;
            if (GetMonth(MonthKey(date)).Days.TryGetValue(DayKey(date), out day)) Merge(result, day);
            return result;
        }

        /// <summary>Per-app totals for a month ("yyyy-MM").</summary>
        public Dictionary<string, Usage> ByAppForMonth(string monthKey)
        {
            Dictionary<string, Usage> result = new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, Usage> day in GetMonth(monthKey).Days.Values) Merge(result, day);
            return result;
        }

        /// <summary>Daily totals for a month, keyed by "yyyy-MM-dd".</summary>
        public Dictionary<string, Usage> ByDayForMonth(string monthKey)
        {
            Dictionary<string, Usage> result = new Dictionary<string, Usage>();
            foreach (KeyValuePair<string, Dictionary<string, Usage>> day in GetMonth(monthKey).Days)
            {
                Usage sum = new Usage();
                foreach (Usage u in day.Value.Values) sum.Add(u);
                result[day.Key] = sum;
            }
            return result;
        }

        /// <summary>Total up and down bytes for a month ("yyyy-MM"), summed over every app and day.</summary>
        public Usage MonthTotal(string monthKey)
        {
            return MonthTotal(monthKey, null);
        }

        /// <summary>As MonthTotal, but skips one app name (used to keep the VPN tunnel carrier out
        /// of totals, since it is the same bytes already counted under the real apps).</summary>
        public Usage MonthTotal(string monthKey, string excludeApp)
        {
            Usage sum = new Usage();
            foreach (Dictionary<string, Usage> day in GetMonth(monthKey).Days.Values)
                foreach (KeyValuePair<string, Usage> app in day)
                    if (excludeApp == null || !string.Equals(app.Key, excludeApp, StringComparison.OrdinalIgnoreCase))
                        sum.Add(app.Value);
            return sum;
        }

        /// <summary>Months that have data, newest first. Always includes the current month.</summary>
        public List<string> AvailableMonths()
        {
            SortedSet<string> months = new SortedSet<string>(StringComparer.Ordinal);
            months.Add(MonthKey(DateTime.Now));
            foreach (string key in _months.Keys) months.Add(key);
            foreach (string file in Directory.GetFiles(_directory, FilePrefix + "*" + FileSuffix))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                string key = name.Substring(FilePrefix.Length);
                DateTime parsed;
                if (DateTime.TryParseExact(key, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                    months.Add(key);
            }
            List<string> list = new List<string>(months);
            list.Reverse();
            return list;
        }

        public void Save()
        {
            foreach (KeyValuePair<string, MonthData> pair in _months)
            {
                if (!pair.Value.Dirty) continue;
                WriteMonth(pair.Key, pair.Value);
                pair.Value.Dirty = false;
            }
        }

        private static void Merge(Dictionary<string, Usage> target, Dictionary<string, Usage> source)
        {
            foreach (KeyValuePair<string, Usage> pair in source)
            {
                Usage total;
                if (!target.TryGetValue(pair.Key, out total))
                {
                    total = new Usage();
                    target[pair.Key] = total;
                }
                total.Add(pair.Value);
            }
        }

        private string MonthPath(string monthKey)
        {
            return Path.Combine(_directory, FilePrefix + monthKey + FileSuffix);
        }

        private MonthData GetMonth(string monthKey)
        {
            MonthData month;
            if (_months.TryGetValue(monthKey, out month)) return month;
            month = ReadMonth(monthKey);
            _months[monthKey] = month;
            return month;
        }

        private MonthData ReadMonth(string monthKey)
        {
            MonthData month = new MonthData();
            string path = MonthPath(monthKey);
            if (!File.Exists(path)) return month;

            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] parts = line.Split('\t');
                long down, up;
                if (parts.Length != 4
                    || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out down)
                    || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out up))
                    continue; // skip a damaged line instead of failing the whole month

                Dictionary<string, Usage> day;
                if (!month.Days.TryGetValue(parts[0], out day))
                {
                    day = new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
                    month.Days[parts[0]] = day;
                }
                Usage usage;
                if (!day.TryGetValue(parts[1], out usage))
                {
                    usage = new Usage();
                    day[parts[1]] = usage;
                }
                usage.Down += down;
                usage.Up += up;
            }
            return month;
        }

        private void WriteMonth(string monthKey, MonthData month)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("# day\tapp\tdownBytes\tupBytes\n");
            List<string> days = new List<string>(month.Days.Keys);
            days.Sort(StringComparer.Ordinal);
            foreach (string day in days)
            {
                foreach (KeyValuePair<string, Usage> app in month.Days[day])
                {
                    sb.Append(day).Append('\t')
                      .Append(app.Key.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')).Append('\t')
                      .Append(app.Value.Down.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(app.Value.Up.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }
            }

            // Write to a temp file, then swap it in, so a crash never leaves a half-written month.
            string path = MonthPath(monthKey);
            string temp = path + ".tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }

    /// <summary>Small key=value settings file next to the data.</summary>
    internal sealed class Settings
    {
        // Label for the merged VPN carrier row, and the processes folded into it by default.
        // The carrier (encrypted tunnel to the VPN server) is the same bytes already counted under
        // the real apps, so it is kept out of the headline total to avoid double counting.
        public const string VpnTunnelLabel = "VPN tunnel";
        private static readonly string[] DefaultVpnProcesses =
            { "openvpn.exe", "openvpnconnect.exe", "openvpnserv.exe", "openvpnserv2.exe", "wireguard.exe", "wg.exe" };

        private readonly string _path;

        public bool CountLan;
        public double CapGb;        // monthly data cap in GB; 0 = no cap
        public string AlertMonth;   // "yyyy-MM" that AlertedLevel applies to
        public int AlertedLevel;    // highest cap alert already shown this month: 0 none, 1 = 80%, 2 = 100%
        public readonly HashSet<string> VpnProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Settings(string directory)
        {
            _path = Path.Combine(directory, "settings.ini");
            bool sawVpn = false;
            if (File.Exists(_path))
            {
                foreach (string line in File.ReadAllLines(_path))
                {
                    string[] kv = line.Split(new[] { '=' }, 2);
                    if (kv.Length != 2) continue;
                    string key = kv[0].Trim();
                    string value = kv[1].Trim();
                    switch (key)
                    {
                        case "countLan": CountLan = value == "true"; break;
                        case "capGb":
                            double gb;
                            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out gb) && gb >= 0) CapGb = gb;
                            break;
                        case "alertMonth": AlertMonth = value; break;
                        case "alertedLevel":
                            int level;
                            if (int.TryParse(value, out level)) AlertedLevel = level;
                            break;
                        case "vpnProcesses":
                            sawVpn = true;
                            foreach (string name in value.Split(','))
                                if (name.Trim().Length > 0) VpnProcesses.Add(name.Trim());
                            break;
                    }
                }
            }
            // First run, or a file written before this key existed: seed the defaults.
            // An explicit empty "vpnProcesses=" is honoured (no VPN folding).
            if (!sawVpn) foreach (string name in DefaultVpnProcesses) VpnProcesses.Add(name);
        }

        /// <summary>Sets the cap and re-arms the alerts so the new value is re-evaluated.</summary>
        public void SetCap(double gb)
        {
            CapGb = gb < 0 ? 0 : gb;
            AlertMonth = null;
            AlertedLevel = 0;
            Save();
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("countLan=").Append(CountLan ? "true" : "false").Append('\n');
            sb.Append("capGb=").Append(CapGb.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("alertMonth=").Append(AlertMonth ?? "").Append('\n');
            sb.Append("alertedLevel=").Append(AlertedLevel.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("vpnProcesses=").Append(string.Join(",", new List<string>(VpnProcesses).ToArray())).Append('\n');
            File.WriteAllText(_path, sb.ToString());
        }
    }
}
