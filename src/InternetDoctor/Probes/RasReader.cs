using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;

namespace InternetDoctor.Probes
{
    /// <summary>켜져 있는 전화 접속·VPN·PPPoE 연결의 장치 종류를 읽는다.</summary>
    internal static class RasReader
    {
        const int BufferTooSmall = 603; // ERROR_BUFFER_TOO_SMALL

        /// <summary>인터페이스의 이름이나 설명과 이름이 같은 연결의 장치 종류("PPPoE", "vpn" 등). 없으면 null.</summary>
        public static string? DeviceType(params string[] names)
        {
            foreach (var c in Connections())
                if (names.Contains(c.EntryName, StringComparer.OrdinalIgnoreCase)) return c.DeviceType;
            return null;
        }

        internal static Connection[] Connections()
        {
            int size = Marshal.SizeOf<Connection>();
            for (int room = 4; ; room *= 2)
            {
                var list = new Connection[room];
                list[0].Size = size;
                int bytes = room * size;
                int error = RasEnumConnections(list, ref bytes, out int count);
                if (error == 0) return list.Take(count).ToArray();
                if (error != BufferTooSmall || room >= 256) throw new Win32Exception(error);
            }
        }

        internal static (int Size, int DeviceType) Layout =>
            (Marshal.SizeOf<Connection>(), (int)Marshal.OffsetOf<Connection>(nameof(Connection.DeviceType)));

        [DllImport("rasapi32.dll", EntryPoint = "RasEnumConnectionsW", CharSet = CharSet.Unicode)]
        static extern int RasEnumConnections([In, Out] Connection[] list, ref int bytes, out int count);

        /// <summary>RASCONNW. ras.h는 x64에서도 4바이트로 맞추므로 Pack = 4다.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        internal struct Connection
        {
            public int Size;
            public IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string EntryName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string DeviceType;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Phonebook;
            public int SubEntry;
            public Guid Entry;
            public int Flags;
            public long LogonSession; // LUID
            public Guid Correlation;
        }
    }
}
