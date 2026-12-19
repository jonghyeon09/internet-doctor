using System;
using System.Linq;
using System.Runtime.InteropServices;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    /// <summary>연결된 와이파이의 신호 세기와 대역. 새로 검색하지 않고 윈도우가 이미 아는 값만 읽는다.</summary>
    internal static class WifiProbe
    {
        const int AccessDenied = 5, CurrentConnection = 7, Connected = 1, AnyBssType = 3;

        public static bool Is24GHz(uint centerFrequencyKhz) => centerFrequencyKhz >= 2_400_000 && centerFrequencyKhz < 2_500_000;

        /// <summary>위치 권한이 없으면 윈도우가 5를 준다. 그 밖의 오류는 이유 없이 모름이다.</summary>
        internal static WifiInfo Failed(int error) => new WifiInfo(null, null, error == AccessDenied);

        public static WifiInfo Read(string adapterId)
        {
            var id = new Guid(adapterId);
            int error = WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle);
            if (error != 0) return Failed(error);
            try
            {
                error = QueryConnection(handle, id, out var connection);
                if (error != 0 || connection.State != Connected) return Failed(error);

                error = QueryFrequency(handle, id, connection.Bssid, out uint? khz);
                if (error == AccessDenied) return Failed(error);
                int signal = (int)Math.Min(connection.SignalQuality, 100u);
                return new WifiInfo(signal, khz.HasValue ? Is24GHz(khz.Value) : (bool?)null, false);
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }

        static int QueryConnection(IntPtr handle, Guid id, out ConnectionAttributes connection)
        {
            connection = default;
            int error = WlanQueryInterface(handle, ref id, CurrentConnection, IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero);
            if (error != 0) return error;
            try { connection = Marshal.PtrToStructure<ConnectionAttributes>(data); }
            finally { WlanFreeMemory(data); }
            return 0;
        }

        /// <summary>연결된 BSSID가 목록에 없으면 khz는 null이다.</summary>
        static int QueryFrequency(IntPtr handle, Guid id, byte[] bssid, out uint? khz)
        {
            khz = null;
            int error = WlanGetNetworkBssList(handle, ref id, IntPtr.Zero, AnyBssType, false, IntPtr.Zero, out IntPtr list);
            if (error != 0) return error;
            try
            {
                int count = Marshal.ReadInt32(list, 4); // WLAN_BSS_LIST: 전체 크기, 개수, 항목들
                for (int i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<BssEntry>(list + 8 + i * Marshal.SizeOf<BssEntry>());
                    if (!entry.Bssid.SequenceEqual(bssid)) continue;
                    if (entry.CenterFrequencyKhz != 0) khz = entry.CenterFrequencyKhz;
                    break;
                }
            }
            finally { WlanFreeMemory(list); }
            return 0;
        }

        internal static (int Connection, int Bss, int Frequency) LayoutSizes =>
            (Marshal.SizeOf<ConnectionAttributes>(), Marshal.SizeOf<BssEntry>(),
             (int)Marshal.OffsetOf<BssEntry>(nameof(BssEntry.CenterFrequencyKhz)));

        [DllImport("wlanapi.dll")]
        static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")]
        static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")]
        static extern int WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr valueType);
        [DllImport("wlanapi.dll")]
        static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid id, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")]
        static extern void WlanFreeMemory(IntPtr memory);

        /// <summary>WLAN_CONNECTION_ATTRIBUTES</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ConnectionAttributes
        {
            public int State, Mode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProfileName;
            public uint SsidLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
            public int BssType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Bssid;
            public int PhyType;
            public uint PhyIndex, SignalQuality, RxRate, TxRate;
            public int SecurityEnabled, OneX, Auth, Cipher;
        }

        /// <summary>WLAN_BSS_ENTRY</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct BssEntry
        {
            public uint SsidLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
            public uint PhyId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Bssid;
            public int BssType, PhyType, Rssi;
            public uint LinkQuality;
            public byte InRegDomain;
            public ushort BeaconPeriod;
            public ulong Timestamp, HostTimestamp;
            public ushort CapabilityInformation;
            public uint CenterFrequencyKhz;
            public uint RateCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 126)] public ushort[] Rates;
            public uint IeOffset, IeSize;
        }
    }
}
