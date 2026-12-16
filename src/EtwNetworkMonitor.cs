using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace NetTally
{
    internal enum AddressScope { Internet, Lan, Loopback }

    /// <summary>Receives one network transfer: process id, bytes, direction and address scope.</summary>
    internal delegate void TransferHandler(int pid, int bytes, bool upload, AddressScope scope);

    /// <summary>
    /// Listens to the Microsoft-Windows-Kernel-Network ETW provider in real time.
    /// It reports the TCP and UDP bytes that each process sends and receives.
    /// Needs administrator rights (ETW sessions are a privileged API).
    /// The struct offsets below are for 64-bit processes only (the build uses /platform:x64).
    /// </summary>
    internal sealed class EtwNetworkMonitor : IDisposable
    {
        private const string SessionName = "NetTally-Network";
        private static readonly Guid KernelNetworkProvider = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");
        private const int KernelNetworkData1 = 0x7DD42A49;

        // EVENT_TRACE_PROPERTIES (x64) is 120 bytes; the session name follows it.
        private const int PropertiesSize = 120;
        private const int PropertiesBufferSize = PropertiesSize + 1024;

        private const uint EventTraceRealTimeMode = 0x00000100;
        private const uint WnodeFlagTracedGuid = 0x00020000;
        private const uint ControlStop = 1;
        private const uint ProcessTraceModeRealTime = 0x00000100;
        private const uint ProcessTraceModeEventRecord = 0x10000000;
        private const ulong InvalidProcessTraceHandle = ulong.MaxValue;
        private const int ErrorAlreadyExists = 183;

        // Keywords: 0x10 = IPv4, 0x20 = IPv6.
        private const ulong KeywordIpv4AndIpv6 = 0x30;
        private const byte LevelVerbose = 5;

        private readonly TransferHandler _handler;
        private readonly EventRecordCallback _callback;
        private ulong _sessionHandle;
        private ulong _traceHandle = InvalidProcessTraceHandle;
        private IntPtr _loggerName = IntPtr.Zero;
        private Thread _thread;
        private bool _disposed;

        public EtwNetworkMonitor(TransferHandler handler)
        {
            _handler = handler;
            _callback = OnEventRecord; // kept in a field so the GC does not collect it
        }

        public void Start()
        {
            StopSession(0); // a previous crash can leave the session running

            IntPtr props = AllocateProperties();
            try
            {
                int err = StartTrace(out _sessionHandle, SessionName, props);
                if (err == ErrorAlreadyExists)
                {
                    StopSession(0);
                    WriteProperties(props);
                    err = StartTrace(out _sessionHandle, SessionName, props);
                }
                if (err != 0) throw new Win32Exception(err, "Could not start the network trace session (StartTrace). Run as administrator.");
            }
            finally
            {
                Marshal.FreeHGlobal(props);
            }

            Guid provider = KernelNetworkProvider;
            int enableErr = EnableTraceEx2(_sessionHandle, ref provider, 1, LevelVerbose, KeywordIpv4AndIpv6, 0, 0, IntPtr.Zero);
            if (enableErr != 0)
            {
                StopSession(_sessionHandle);
                throw new Win32Exception(enableErr, "Could not enable the Kernel-Network provider (EnableTraceEx2).");
            }

            EventTraceLogfile logfile = new EventTraceLogfile();
            _loggerName = Marshal.StringToHGlobalUni(SessionName);
            logfile.LoggerName = _loggerName;
            logfile.ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord;
            logfile.EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback);

            _traceHandle = OpenTrace(ref logfile);
            if (_traceHandle == InvalidProcessTraceHandle)
            {
                int openErr = Marshal.GetLastWin32Error();
                StopSession(_sessionHandle);
                throw new Win32Exception(openErr, "Could not open the network trace (OpenTrace).");
            }

            _thread = new Thread(ProcessLoop);
            _thread.IsBackground = true;
            _thread.Name = "NetTally ETW";
            _thread.Start();
        }

        private void ProcessLoop()
        {
            // Blocks until the session stops.
            ProcessTrace(new ulong[] { _traceHandle }, 1, IntPtr.Zero, IntPtr.Zero);
        }

        // EVENT_RECORD (x64) offsets: EventHeader.ProviderId = 24, EventDescriptor.Id = 40,
        // UserDataLength = 86, UserData = 96.
        private void OnEventRecord(IntPtr record)
        {
            try
            {
                if (Marshal.ReadInt32(record, 24) != KernelNetworkData1) return;

                int id = (ushort)Marshal.ReadInt16(record, 40);
                bool upload;
                bool ipv6;
                switch (id)
                {
                    case 10: case 42: upload = true; ipv6 = false; break;  // TCPv4 / UDPv4 send
                    case 11: case 43: upload = false; ipv6 = false; break; // TCPv4 / UDPv4 receive
                    case 26: case 58: upload = true; ipv6 = true; break;   // TCPv6 / UDPv6 send
                    case 27: case 59: upload = false; ipv6 = true; break;  // TCPv6 / UDPv6 receive
                    default: return;
                }

                int length = (ushort)Marshal.ReadInt16(record, 86);
                IntPtr data = Marshal.ReadIntPtr(record, 96);
                // Payload: PID (4), size (4), daddr (4 or 16), saddr (4 or 16), dport, sport, ...
                if (data == IntPtr.Zero || length < (ipv6 ? 40 : 16)) return;

                int pid = Marshal.ReadInt32(data, 0);
                int size = Marshal.ReadInt32(data, 4);
                if (size <= 0) return;

                AddressScope scope = ipv6
                    ? Combine(ClassifyV6(data, 8), ClassifyV6(data, 24))
                    : Combine(ClassifyV4(data, 8), ClassifyV4(data, 12));

                _handler(pid, size, upload, scope);
            }
            catch
            {
                // Never let an exception escape into the native ETW callback.
            }
        }

        private static AddressScope Combine(AddressScope a, AddressScope b)
        {
            if (a == AddressScope.Loopback || b == AddressScope.Loopback) return AddressScope.Loopback;
            if (a == AddressScope.Lan && b == AddressScope.Lan) return AddressScope.Lan;
            return AddressScope.Internet;
        }

        private static AddressScope ClassifyV4(IntPtr data, int offset)
        {
            byte b0 = Marshal.ReadByte(data, offset);
            byte b1 = Marshal.ReadByte(data, offset + 1);
            return ClassifyV4Bytes(b0, b1, Marshal.ReadByte(data, offset + 2), Marshal.ReadByte(data, offset + 3));
        }

        private static AddressScope ClassifyV4Bytes(byte b0, byte b1, byte b2, byte b3)
        {
            if (b0 == 127) return AddressScope.Loopback;
            if (b0 == 10) return AddressScope.Lan;
            if (b0 == 172 && b1 >= 16 && b1 <= 31) return AddressScope.Lan;
            if (b0 == 192 && b1 == 168) return AddressScope.Lan;
            if (b0 == 169 && b1 == 254) return AddressScope.Lan;  // link-local
            if (b0 >= 224) return AddressScope.Lan;                // multicast and broadcast
            if (b0 == 0 && b1 == 0 && b2 == 0 && b3 == 0) return AddressScope.Lan;
            return AddressScope.Internet;
        }

        private static AddressScope ClassifyV6(IntPtr data, int offset)
        {
            byte[] a = new byte[16];
            Marshal.Copy(new IntPtr(data.ToInt64() + offset), a, 0, 16);

            bool zeroPrefix = true;
            for (int i = 0; i < 10; i++) if (a[i] != 0) { zeroPrefix = false; break; }
            if (zeroPrefix && a[10] == 0xFF && a[11] == 0xFF) return ClassifyV4Bytes(a[12], a[13], a[14], a[15]); // IPv4-mapped
            if (zeroPrefix && a[10] == 0 && a[11] == 0 && a[12] == 0 && a[13] == 0 && a[14] == 0)
            {
                if (a[15] == 1) return AddressScope.Loopback; // ::1
                if (a[15] == 0) return AddressScope.Lan;      // ::
            }
            if (a[0] == 0xFE && (a[1] & 0xC0) == 0x80) return AddressScope.Lan; // fe80::/10 link-local
            if ((a[0] & 0xFE) == 0xFC) return AddressScope.Lan;                 // fc00::/7 unique local
            if (a[0] == 0xFF) return AddressScope.Lan;                          // multicast
            return AddressScope.Internet;
        }

        private static IntPtr AllocateProperties()
        {
            IntPtr props = Marshal.AllocHGlobal(PropertiesBufferSize);
            WriteProperties(props);
            return props;
        }

        private static void WriteProperties(IntPtr props)
        {
            Marshal.Copy(new byte[PropertiesBufferSize], 0, props, PropertiesBufferSize);
            Marshal.WriteInt32(props, 0, PropertiesBufferSize);           // Wnode.BufferSize
            Marshal.WriteInt32(props, 40, 1);                             // Wnode.ClientContext = QPC clock
            Marshal.WriteInt32(props, 44, unchecked((int)WnodeFlagTracedGuid)); // Wnode.Flags
            Marshal.WriteInt32(props, 48, 16);                            // BufferSize in KB
            Marshal.WriteInt32(props, 52, 2);                             // MinimumBuffers
            Marshal.WriteInt32(props, 56, 16);                            // MaximumBuffers
            Marshal.WriteInt32(props, 64, unchecked((int)EventTraceRealTimeMode)); // LogFileMode
            Marshal.WriteInt32(props, 68, 1);                             // FlushTimer: 1 second
            Marshal.WriteInt32(props, 116, PropertiesSize);               // LoggerNameOffset
        }

        private static void StopSession(ulong handle)
        {
            IntPtr props = AllocateProperties();
            try
            {
                ControlTrace(handle, handle == 0 ? SessionName : null, props, ControlStop);
            }
            finally
            {
                Marshal.FreeHGlobal(props);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_sessionHandle != 0) StopSession(_sessionHandle);
            if (_traceHandle != InvalidProcessTraceHandle) CloseTrace(_traceHandle);
            if (_thread != null) _thread.Join(2000);
            if (_loggerName != IntPtr.Zero) Marshal.FreeHGlobal(_loggerName);
        }

        // ---- Native API ----

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void EventRecordCallback(IntPtr eventRecord);

        // EVENT_TRACE_LOGFILEW, x64: 448 bytes. Only the fields this class sets are declared.
        [StructLayout(LayoutKind.Explicit, Size = 448)]
        private struct EventTraceLogfile
        {
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(424)] public IntPtr EventRecordCallback;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartTraceW")]
        private static extern int StartTrace(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ControlTraceW")]
        private static extern int ControlTrace(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll")]
        private static extern int EnableTraceEx2(ulong sessionHandle, ref Guid providerId, uint controlCode, byte level,
            ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

        [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "OpenTraceW")]
        private static extern ulong OpenTrace(ref EventTraceLogfile logfile);

        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong traceHandle);
    }
}
