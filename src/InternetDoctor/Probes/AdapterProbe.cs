using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using InternetDoctor.Model;
using Microsoft.Win32;

namespace InternetDoctor.Probes
{
    /// <summary>Adapter의 SupportsGigabit은 여기서 읽지 않는다(항상 false). Index는 Adapter의 인터페이스 번호다.
    /// LinkId는 실제 선이나 무선에 연결된 어댑터의 Id이고, 알 수 없으면 null이다.</summary>
    internal sealed record AdapterChoice(AdapterInfo? Adapter, int Index, bool VpnActive, string? LinkId)
    {
        public static readonly AdapterChoice None = new AdapterChoice(null, 0, false, null);
    }

    internal sealed record Nic(int Index, string Id, string Description, int Type, bool IsHardware, ulong ReceiveBitsPerSecond,
        bool IsUp, string? Gateway, uint Metric, string? RasDeviceType = null);

    /// <summary>TCP/IP가 묶이지 않은 것까지 포함한 네트워크 인터페이스 한 줄.</summary>
    internal sealed record LinkRow(Guid Id, int Type, ulong ReceiveBitsPerSecond, bool IsHardware, bool IsFilter, bool IsUp);

    /// <summary>지금 쓰는 어댑터와 그 DNS 설정을 읽는다.</summary>
    internal static class AdapterProbe
    {
        const int LoopbackType = 24, WifiType = 71, PppType = 23;
        const int HardwareFlag = 1, FilterFlag = 2, OperStatusUp = 1;
        const uint AnchorAddress = 0x01010101; // 1.1.1.1
        /// <summary>DNS 서버를 적어 두는 값. 어댑터의 것과, 윈도우 11 설정 앱이 네트워크 프로필마다 정하는 것이다.
        /// ProfileNameServer라는 이름은 DNS_INTERFACE_SETTINGS 문서에 있지만, 레지스트리의 자리는 문서로 확인하지 못했다.</summary>
        internal const string ForAdapter = "NameServer", ForProfile = "ProfileNameServer";
        const string Services = @"SYSTEM\CurrentControlSet\Services\";

        static readonly HashSet<IPAddress> WindowsDefaultV6Dns = new HashSet<IPAddress>(
            new[] { "fec0:0:0:ffff::1", "fec0:0:0:ffff::2", "fec0:0:0:ffff::3" }.Select(IPAddress.Parse));

        public static AdapterChoice Read()
        {
            var systemNics = SafeRead.Value(NetworkInterface.GetAllNetworkInterfaces, new NetworkInterface[0]);
            var metrics = SafeRead.Value(DefaultRouteMetrics, new Dictionary<int, uint>());
            var found = systemNics
                .Select(n => (System: n, Nic: SafeRead.Value<Nic?>(() => ReadNic(n, metrics), null)))
                .Where(x => x.Nic != null).ToList();

            var (nic, vpn) = Choose(ReadBestRoute, found.Select(x => x.Nic!).ToList());
            if (nic == null) return new AdapterChoice(null, 0, vpn, null);
            var dns = ReadDns(nic.Id, found.First(x => x.Nic == nic).System);
            var links = IsHyperVSwitch(nic) ? SafeRead.Value(ReadLinkRows, new LinkRow[0]) : new LinkRow[0];
            return Describe(nic, links, dns, vpn);
        }

        internal static AdapterChoice Describe(Nic nic, IReadOnlyList<LinkRow> links, DnsConfig dns, bool vpn)
        {
            string? linkId = nic.Id;
            int type = nic.Type;
            ulong bits = nic.ReceiveBitsPerSecond;
            if (IsHyperVSwitch(nic))
            {
                // 가상 스위치의 속도는 실제 선의 속도가 아니다
                var real = RealLink(links);
                linkId = real?.Id.ToString("B").ToUpperInvariant();
                type = real?.Type ?? 0;
                bits = real?.ReceiveBitsPerSecond ?? 0;
            }
            return new AdapterChoice(
                new AdapterInfo(nic.Id, nic.Description, type == WifiType, LinkMbps(bits), false, nic.Gateway, dns),
                nic.Index, vpn, linkId);
        }

        /// <summary>와이파이 장치가 있는지. 꺼져 있거나 연결되지 않은 것도 센다. 읽지 못하면 예외.</summary>
        public static bool HasWifi() => HasWifi(ReadLinkRows());

        internal static bool HasWifi(IEnumerable<LinkRow> rows) => rows.Any(r => r.Type == WifiType && r.IsHardware && !r.IsFilter);

        /// <summary>켜져 있는 하드웨어가 하나뿐일 때만 그것이 실제 연결이다. 필터 인터페이스와 겹친 줄은 세지 않는다.</summary>
        internal static LinkRow? RealLink(IEnumerable<LinkRow> rows)
        {
            var hardware = rows.Where(r => r.IsUp && r.IsHardware && !r.IsFilter).GroupBy(r => r.Id).Select(g => g.First()).ToList();
            return hardware.Count == 1 ? hardware[0] : null;
        }

        /// <summary>경로를 읽지 못했으면 VPN인지도 알 수 없으므로 어댑터를 고르지 않는다. readBest의 null은 경로가 없다는 뜻이다.</summary>
        internal static (Nic? Adapter, bool Vpn) Choose(Func<Nic?> readBest, IReadOnlyList<Nic> nics)
        {
            Nic? best;
            try { best = readBest(); }
            catch (Exception) { return (null, false); }
            return Choose(best, nics);
        }

        /// <summary>ERROR_NOT_FOUND, ERROR_NETWORK_UNREACHABLE, ERROR_HOST_UNREACHABLE. 다른 오류는 읽기 실패다.</summary>
        internal static bool IsNoRoute(int error) => error == 1168 || error == 1231 || error == 1232;

        /// <summary>최적 경로의 어댑터를 쓴다. 경로가 없으면 게이트웨이가 있는 물리 어댑터를 쓴다. 최적 경로가 VPN이면
        /// 게이트웨이가 있는 물리 어댑터, Hyper-V 가상 스위치, VPN이 아닌 다른 어댑터 순서로 고른다.</summary>
        internal static (Nic? Adapter, bool Vpn) Choose(Nic? best, IReadOnlyList<Nic> nics)
        {
            var withGateway = nics.Where(n => n.IsUp && n.Gateway != null).OrderBy(n => n.Metric).ToList();
            var physical = withGateway.FirstOrDefault(n => n.IsHardware && !IsVpn(n));
            if (best != null && best.Type != LoopbackType)
            {
                if (IsVpn(best))
                    return (physical ?? withGateway.FirstOrDefault(IsHyperVSwitch) ?? withGateway.FirstOrDefault(n => !IsVpn(n)), true);
                var active = nics.FirstOrDefault(n => n.Index == best.Index && n.IsUp);
                if (active != null) return (active, false);
            }
            return (physical, false);
        }

        static bool IsVpn(Nic n) => PcStateProbe.IsVpn(n.Type, n.IsHardware, n.Description, n.RasDeviceType);

        static bool IsHyperVSwitch(Nic n) =>
            !n.IsHardware && n.Description.StartsWith(PcStateProbe.HyperVSwitch, StringComparison.OrdinalIgnoreCase);

        /// <summary>모르는 속도(모든 비트가 1)는 0이다.</summary>
        internal static double LinkMbps(ulong bitsPerSecond) => bitsPerSecond == ulong.MaxValue ? 0 : bitsPerSecond / 1_000_000.0;

        /// <summary>어댑터가 지금까지 주고받은 바이트의 합.</summary>
        public static ulong Bytes(int index)
        {
            var row = ReadRow(new IfRow { InterfaceIndex = (uint)index });
            return row.InOctets + row.OutOctets;
        }

        /// <summary>경로가 없으면 null, 읽지 못했으면 예외.</summary>
        internal static Nic? ReadBestRoute()
        {
            int error = GetBestInterface(AnchorAddress, out uint index);
            if (IsNoRoute(error)) return null;
            Check(error);
            // 어댑터 목록에 없는 VPN도 알아볼 수 있게 번호로 바로 읽는다
            return ToNic(ReadRow(new IfRow { InterfaceIndex = index }), "", true, null, uint.MaxValue);
        }

        internal static int InterfaceIndex(NetworkInterface n) => (int)ReadRow(n).InterfaceIndex;

        static Nic ReadNic(NetworkInterface n, IReadOnlyDictionary<int, uint> metrics)
        {
            var row = ReadRow(n);
            var gateway = n.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            uint metric = metrics.TryGetValue((int)row.InterfaceIndex, out uint m) ? m : uint.MaxValue;
            return ToNic(row, n.Id, n.OperationalStatus == OperationalStatus.Up, gateway?.ToString(), metric);
        }

        static Nic ToNic(IfRow row, string id, bool up, string? gateway, uint metric) =>
            new Nic((int)row.InterfaceIndex, id, row.Description, (int)row.Type, (row.Flags & HardwareFlag) != 0, row.ReceiveLinkSpeed, up, gateway, metric,
                row.Type == PppType ? SafeRead.Value(() => RasReader.DeviceType(row.Alias, row.Description), null) : null);

        static DnsConfig ReadDns(string id, NetworkInterface nic)
        {
            var (v4, v6) = SafeRead.Value(() => SplitDns(nic.GetIPProperties().DnsAddresses), (new string[0], new string[0]));
            var (v4Manual, v6Manual, perProfile) = Manual((service, name) => NameServer(service, id, name));
            return new DnsConfig(v4, v6, v4Manual, v6Manual, SafeRead.Value(() => HasEncryptedDns(id), true), perProfile);
        }

        /// <summary>윈도우 기본 IPv6 DNS(fec0…)는 뺀다. 링크 로컬 주소(fe80::1%12)는 영역 번호가 있어야 물어볼 수 있으므로 그대로 둔다.</summary>
        internal static (string[] V4, string[] V6) SplitDns(IEnumerable<IPAddress> addresses)
        {
            var servers = addresses.Where(a => !WindowsDefaultV6Dns.Contains(new IPAddress(a.GetAddressBytes()))).Distinct().ToList();
            string[] Of(AddressFamily family) => servers.Where(a => a.AddressFamily == family).Select(a => a.ToString()).ToArray();
            return (Of(AddressFamily.InterNetwork), Of(AddressFamily.InterNetworkV6));
        }

        /// <summary>사용자가 정한 것인지를 값의 글자로 정한다. read는 서비스(Tcpip·Tcpip6)와 값 이름으로 읽는다.
        /// 키나 값이 없으면 아니다. 읽지 못했으면 사용자가 정한 것일 수 있다고 본다.</summary>
        internal static (bool V4, bool V6, bool PerProfile) Manual(Func<string, string, string> read)
        {
            bool IsSet(string service, string name) => SafeRead.Value(() => !string.IsNullOrWhiteSpace(read(service, name)), true);
            bool v4 = IsSet("Tcpip", ForProfile), v6 = IsSet("Tcpip6", ForProfile);
            return (v4 || IsSet("Tcpip", ForAdapter), v6 || IsSet("Tcpip6", ForAdapter), v4 || v6);
        }

        /// <summary>직접 정한 DNS 서버 목록 그대로. name은 ForAdapter나 ForProfile. 정하지 않았으면(키나 값이 없음) 빈 글자, 모르는 형식이면 예외.</summary>
        internal static string NameServer(string service, string id, string name)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(Services + service + @"\Parameters\Interfaces\" + id))
                return (string)(key?.GetValue(name) ?? "");
        }

        internal static bool HasEncryptedDns(string id)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(Services + @"Dnscache\InterfaceSpecificParameters\" + id + @"\DohInterfaceSettings"))
                return key != null && key.SubKeyCount > 0;
        }

        /// <summary>인터페이스 번호별 기본 경로(0.0.0.0/0)의 가장 낮은 메트릭.</summary>
        internal static Dictionary<int, uint> DefaultRouteMetrics()
        {
            int size = 0;
            GetIpForwardTable(IntPtr.Zero, ref size, false);
            size += 10 * Marshal.SizeOf<RouteRow>(); // 그사이 경로가 늘어날 수 있다
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                Check(GetIpForwardTable(buffer, ref size, false));
                return Enumerable.Range(0, Marshal.ReadInt32(buffer))
                    .Select(i => Marshal.PtrToStructure<RouteRow>(buffer + 4 + i * Marshal.SizeOf<RouteRow>()))
                    .Where(r => r.Destination == 0 && r.Mask == 0)
                    .GroupBy(r => (int)r.InterfaceIndex)
                    .ToDictionary(g => g.Key, g => g.Min(r => r.Metric1));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>모든 인터페이스. 외부 Hyper-V 스위치에 묶인 물리 어댑터는 TCP/IP가 풀려 있어 NetworkInterface에는 나오지 않는다.</summary>
        internal static LinkRow[] ReadLinkRows()
        {
            Check(GetIfTable2(out IntPtr table));
            try
            {
                int size = Marshal.SizeOf<IfRow>();
                return Enumerable.Range(0, Marshal.ReadInt32(table)) // MIB_IF_TABLE2: 개수, 8바이트 자리부터 항목들
                    .Select(i => Marshal.PtrToStructure<IfRow>(table + 8 + i * size))
                    .Select(r => new LinkRow(r.InterfaceGuid, (int)r.Type, r.ReceiveLinkSpeed,
                        (r.Flags & HardwareFlag) != 0, (r.Flags & FilterFlag) != 0, r.OperStatus == OperStatusUp))
                    .ToArray();
            }
            finally { FreeMibTable(table); }
        }

        static IfRow ReadRow(NetworkInterface n)
        {
            var guid = new Guid(n.Id);
            // PPP 연결은 GUID로 찾지 못할 수 있어 그때는 번호로 읽는다
            return ReadRow(ConvertInterfaceGuidToLuid(ref guid, out ulong luid) == 0
                ? new IfRow { InterfaceLuid = luid }
                : new IfRow { InterfaceIndex = (uint)n.GetIPProperties().GetIPv4Properties().Index });
        }

        static IfRow ReadRow(IfRow key)
        {
            Check(GetIfEntry2(ref key));
            return key;
        }

        static void Check(int error)
        {
            if (error != 0) throw new NetworkInformationException(error);
        }

        internal static int RowSize => Marshal.SizeOf<IfRow>();

        [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint destination, out uint index);
        [DllImport("iphlpapi.dll")] static extern int GetIfTable2(out IntPtr table);
        [DllImport("iphlpapi.dll")] static extern void FreeMibTable(IntPtr table);
        [DllImport("iphlpapi.dll")] static extern int GetIfEntry2(ref IfRow row);
        [DllImport("iphlpapi.dll")] static extern int ConvertInterfaceGuidToLuid(ref Guid guid, out ulong luid);
        [DllImport("iphlpapi.dll")] static extern int GetIpForwardTable(IntPtr table, ref int size, bool order);

        /// <summary>MIB_IPFORWARDROW</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct RouteRow
        {
            public uint Destination, Mask, Policy, NextHop, InterfaceIndex, Type, Protocol, Age, NextHopAs;
            public uint Metric1, Metric2, Metric3, Metric4, Metric5;
        }

        /// <summary>MIB_IF_ROW2</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct IfRow
        {
            public ulong InterfaceLuid;
            public uint InterfaceIndex;
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Alias;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Description;
            public uint PhysicalAddressLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
            public uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
            public byte Flags; // InterfaceAndOperStatusFlags
            public uint OperStatus, AdminStatus, MediaConnectState;
            public Guid NetworkGuid;
            public uint ConnectionType;
            public ulong TransmitLinkSpeed, ReceiveLinkSpeed;
            public ulong InOctets, InUcastPkts, InNUcastPkts, InDiscards, InErrors, InUnknownProtos;
            public ulong InUcastOctets, InMulticastOctets, InBroadcastOctets;
            public ulong OutOctets, OutUcastPkts, OutNUcastPkts, OutDiscards, OutErrors;
            public ulong OutUcastOctets, OutMulticastOctets, OutBroadcastOctets, OutQLen;
        }
    }
}
