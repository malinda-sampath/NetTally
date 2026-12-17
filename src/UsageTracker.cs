using System;
using System.Collections.Generic;

namespace NetTally
{
    /// <summary>
    /// Collects transfers from the ETW thread into a pending batch.
    /// The UI thread takes the batch once a second.
    /// </summary>
    internal sealed class UsageTracker
    {
        private readonly object _sync = new object();
        private Dictionary<string, Usage> _pending = NewMap();
        private volatile bool _countLan;
        // Read on the ETW thread, replaced (never mutated) on the UI thread; volatile for visibility.
        private volatile HashSet<string> _vpnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool CountLan
        {
            get { return _countLan; }
            set { _countLan = value; }
        }

        /// <summary>Process names whose traffic is the VPN carrier, folded into one "VPN tunnel" row.</summary>
        public void SetVpnNames(IEnumerable<string> names)
        {
            _vpnNames = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        // Called on the ETW thread for every send/receive event.
        public void OnTransfer(int pid, int bytes, bool upload, AddressScope scope)
        {
            if (scope == AddressScope.Loopback) return;
            if (scope == AddressScope.Lan && !_countLan) return;

            string app = ProcessNames.Get(pid);
            if (_vpnNames.Contains(app)) app = Settings.VpnTunnelLabel;
            lock (_sync)
            {
                Usage usage;
                if (!_pending.TryGetValue(app, out usage))
                {
                    usage = new Usage();
                    _pending[app] = usage;
                }
                if (upload) usage.Up += bytes; else usage.Down += bytes;
            }
        }

        public Dictionary<string, Usage> TakePending()
        {
            lock (_sync)
            {
                Dictionary<string, Usage> batch = _pending;
                _pending = NewMap();
                return batch;
            }
        }

        private static Dictionary<string, Usage> NewMap()
        {
            return new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Bytes per second per app. Apps stay listed for a few idle seconds so rows don't flicker.</summary>
    internal sealed class LiveRates
    {
        private const int KeepIdleSeconds = 10;
        private readonly Dictionary<string, Usage> _rates = new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _idle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public long TotalDown { get; private set; }
        public long TotalUp { get; private set; }

        public void Update(Dictionary<string, Usage> batch, double seconds)
        {
            if (seconds <= 0) seconds = 1;

            foreach (string app in new List<string>(_rates.Keys))
            {
                if (batch.ContainsKey(app)) continue;
                int idle = _idle[app] + 1;
                if (idle > KeepIdleSeconds)
                {
                    _rates.Remove(app);
                    _idle.Remove(app);
                }
                else
                {
                    _idle[app] = idle;
                    _rates[app] = new Usage();
                }
            }

            long down = 0, up = 0;
            foreach (KeyValuePair<string, Usage> pair in batch)
            {
                Usage rate = new Usage();
                rate.Down = (long)(pair.Value.Down / seconds);
                rate.Up = (long)(pair.Value.Up / seconds);
                _rates[pair.Key] = rate;
                _idle[pair.Key] = 0;
                down += rate.Down;
                up += rate.Up;
            }
            TotalDown = down;
            TotalUp = up;
        }

        public Dictionary<string, Usage> Snapshot()
        {
            return new Dictionary<string, Usage>(_rates, StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static class Format
    {
        private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        public static string Bytes(long bytes)
        {
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            if (unit == 0) return bytes + " B";
            return value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00") + " " + Units[unit];
        }

        public static string Rate(long bytesPerSecond)
        {
            return Bytes(bytesPerSecond) + "/s";
        }
    }
}
