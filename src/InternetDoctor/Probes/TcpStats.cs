using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

namespace InternetDoctor.Probes
{
    /// <summary>MIB_TCPROW. 주소와 포트는 네트워크 바이트 순서 그대로 둔다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Tcp4Row { public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort; }

    /// <summary>MIB_TCPROW_OWNER_PID.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Tcp4OwnerRow { public Tcp4Row Row; public uint Pid; }

    /// <summary>MIB_TCP6ROW. 상태가 맨 앞이다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Tcp6Row
    {
        public uint State;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddress;
        public uint LocalScope, LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddress;
        public uint RemoteScope, RemotePort;
    }

    /// <summary>MIB_TCP6ROW_OWNER_PID. MIB_TCP6ROW와 달리 상태가 뒤에 있다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Tcp6OwnerRow
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddress;
        public uint LocalScope, LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddress;
        public uint RemoteScope, RemotePort, State, Pid;
    }

    /// <summary>TCP_ESTATS_DATA_ROD_v0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TcpDataCounters
    {
        public ulong DataBytesOut, DataSegsOut, DataBytesIn, DataSegsIn, SegsOut, SegsIn;
        public uint SoftErrors, SoftErrorReason, SndUna, SndNxt, SndMax;
        public ulong ThruBytesAcked;
        public uint RcvNxt;
        public ulong ThruBytesReceived;
    }

    /// <summary>열려 있는 TCP 연결 하나. V4와 V6 중 하나만 있다.</summary>
    internal sealed record TcpConnection(int Pid, Tcp4Row? V4, Tcp6Row? V6)
    {
        public IPAddress Local => V4 is Tcp4Row v4 ? new IPAddress(v4.LocalAddress) : new IPAddress(V6!.Value.LocalAddress);
        public IPAddress Remote => V4 is Tcp4Row v4 ? new IPAddress(v4.RemoteAddress) : new IPAddress(V6!.Value.RemoteAddress);
    }

    /// <summary>Bytes는 주고받은 바이트의 합이고, 수집이 꺼져 있으면 뜻이 없다.</summary>
    internal sealed record TcpReading(bool Collecting, ulong Bytes);

    internal interface ITcpStats
    {
        /// <summary>다른 PC와 연결된 것만. 읽지 못한 종류(IPv4·IPv6)는 빠진다.</summary>
        IReadOnlyList<TcpConnection> Connections();
        /// <summary>읽지 못하면(닫힌 연결 포함) null.</summary>
        TcpReading? Read(TcpConnection connection);
        /// <summary>윈도우 오류 번호. 0이면 성공, 관리자 권한이 없으면 5.</summary>
        int SetCollecting(TcpConnection connection, bool on);
    }

    internal sealed class TcpStats : ITcpStats
    {
        const int InsufficientBuffer = 122, OwnerPidConnections = 4, DataStats = 1, Established = 5, Attempts = 5;
        const int Ipv4 = 2, Ipv6 = 23;

        public IReadOnlyList<TcpConnection> Connections() =>
            SafeRead.Value(Ipv4Connections, new TcpConnection[0]).Concat(SafeRead.Value(Ipv6Connections, new TcpConnection[0])).Where(c => IsRemote(c.Local, c.Remote)).ToList();

        /// <summary>이 PC 안에서 오가는 것까지 모두.</summary>
        internal static TcpConnection[] Ipv4Connections() => ReadTable<Tcp4OwnerRow>(Ipv4)
            .Where(r => r.Row.State == Established).Select(r => new TcpConnection((int)r.Pid, r.Row, null)).ToArray();

        internal static TcpConnection[] Ipv6Connections() => ReadTable<Tcp6OwnerRow>(Ipv6)
            .Where(r => r.State == Established).Select(r => new TcpConnection((int)r.Pid, null, ToRow(r))).ToArray();

        internal static Tcp6Row ToRow(Tcp6OwnerRow r) => new Tcp6Row
        {
            State = r.State,
            LocalAddress = r.LocalAddress, LocalScope = r.LocalScope, LocalPort = r.LocalPort,
            RemoteAddress = r.RemoteAddress, RemoteScope = r.RemoteScope, RemotePort = r.RemotePort,
        };

        /// <summary>이 PC 안에서만 오가는 연결은 인터넷 사용량이 아니다.</summary>
        internal static bool IsRemote(IPAddress local, IPAddress remote)
        {
            if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
            if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
            return !IPAddress.IsLoopback(remote) && !remote.Equals(local);
        }

        static T[] ReadTable<T>(int family) where T : struct
        {
            int size = 0;
            for (int i = 0; i < Attempts; i++)
            {
                IntPtr buffer = size == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(size);
                try
                {
                    int error = GetExtendedTcpTable(buffer, ref size, false, family, OwnerPidConnections, 0);
                    if (error == InsufficientBuffer) continue; // 그사이 연결이 늘 수 있다
                    if (error != 0) throw new InvalidOperationException($"tcp table failed with {error}");
                    if (buffer == IntPtr.Zero) return new T[0];
                    int count = Marshal.ReadInt32(buffer), rowSize = Marshal.SizeOf<T>();
                    return Enumerable.Range(0, count).Select(n => Marshal.PtrToStructure<T>(buffer + sizeof(int) + n * rowSize)).ToArray();
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("tcp table keeps growing");
        }

        public TcpReading? Read(TcpConnection c)
        {
            int size = Marshal.SizeOf<TcpDataCounters>();
            int error;
            byte collecting;
            TcpDataCounters data;
            if (c.V4 is Tcp4Row v4) error = GetPerTcpConnectionEStats(ref v4, DataStats, out collecting, 0, sizeof(byte), IntPtr.Zero, 0, 0, out data, 0, size);
            else
            {
                var v6 = c.V6!.Value;
                error = GetPerTcp6ConnectionEStats(ref v6, DataStats, out collecting, 0, sizeof(byte), IntPtr.Zero, 0, 0, out data, 0, size);
            }
            return error == 0 ? new TcpReading(collecting != 0, data.DataBytesIn + data.DataBytesOut) : null;
        }

        public int SetCollecting(TcpConnection c, bool on)
        {
            byte enable = on ? (byte)1 : (byte)0; // TCP_ESTATS_DATA_RW_v0는 BOOLEAN 하나다
            if (c.V4 is Tcp4Row v4) return SetPerTcpConnectionEStats(ref v4, DataStats, ref enable, 0, sizeof(byte), 0);
            var v6 = c.V6!.Value;
            return SetPerTcp6ConnectionEStats(ref v6, DataStats, ref enable, 0, sizeof(byte), 0);
        }

        [DllImport("iphlpapi.dll")]
        static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, int reserved);
        [DllImport("iphlpapi.dll")]
        static extern int GetPerTcpConnectionEStats(ref Tcp4Row row, int type, out byte rw, int rwVersion, int rwSize,
            IntPtr ros, int rosVersion, int rosSize, out TcpDataCounters rod, int rodVersion, int rodSize);
        [DllImport("iphlpapi.dll")]
        static extern int GetPerTcp6ConnectionEStats(ref Tcp6Row row, int type, out byte rw, int rwVersion, int rwSize,
            IntPtr ros, int rosVersion, int rosSize, out TcpDataCounters rod, int rodVersion, int rodSize);
        [DllImport("iphlpapi.dll")]
        static extern int SetPerTcpConnectionEStats(ref Tcp4Row row, int type, ref byte rw, int rwVersion, int rwSize, int offset);
        [DllImport("iphlpapi.dll")]
        static extern int SetPerTcp6ConnectionEStats(ref Tcp6Row row, int type, ref byte rw, int rwVersion, int rwSize, int offset);
    }
}
