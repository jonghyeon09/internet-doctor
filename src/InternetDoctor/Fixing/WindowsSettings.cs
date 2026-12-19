using System;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Microsoft.Win32;

namespace InternetDoctor.Fixing
{
    /// <summary>이 PC의 실제 설정. Apply는 진짜로 바꾸므로 자동 시험에서 부르지 않는다.</summary>
    internal sealed class WindowsSettings : ISettings
    {
        const int SettingsChanged = 39, Refresh = 37; // INTERNET_OPTION_*
        static readonly TimeSpan MethodLimit = TimeSpan.FromSeconds(15);

        public bool AdapterExists(string id) => Find(id) != null;

        public DnsConfig ReadDns(string id)
        {
            var nic = Find(id) ?? throw new InvalidOperationException("adapter not found");
            var (v4, v4Profile) = Configured("Tcpip", AddressFamily.InterNetwork);
            var (v6, v6Profile) = Configured("Tcpip6", AddressFamily.InterNetworkV6);
            (string[], bool) Configured(string service, AddressFamily family) => WindowsSettings.Configured(
                AdapterProbe.NameServer(service, nic.Id, AdapterProbe.ForAdapter), AdapterProbe.NameServer(service, nic.Id, AdapterProbe.ForProfile), family);
            var inUse = AdapterProbe.SplitDns(nic.GetIPProperties().DnsAddresses);
            return new DnsConfig(v4.Length > 0 ? v4 : inUse.V4, v6.Length > 0 ? v6 : inUse.V6, v4.Length > 0, v6.Length > 0,
                AdapterProbe.HasEncryptedDns(nic.Id), v4Profile || v6Profile);
        }

        public bool IsIpv6Enabled(string id) =>
            (Find(id) ?? throw new InvalidOperationException("adapter not found")).Supports(NetworkInterfaceComponent.IPv6);

        /// <summary>직접 정한 주소. 네트워크 프로필에 정한 것은 우리가 다시 써 줄 수 없으므로 예외다. 다만 어댑터에 정한 것과 똑같으면 읽고 PerProfile로 알린다.
        /// 어떤 PC는 어댑터에 쓴 값을 프로필에도 옮겨 적는다고 하므로, 우리가 바꾼 것을 확인하고 되돌릴 수 있어야 한다.</summary>
        internal static (string[] Servers, bool PerProfile) Configured(string adapter, string profile, AddressFamily family)
        {
            var servers = ParseNameServers(adapter, family);
            var ofProfile = ParseNameServers(profile, family);
            if (ofProfile.Length > 0 && !ofProfile.SequenceEqual(servers)) throw new InvalidOperationException("dns set per network profile cannot be restored");
            return (servers, ofProfile.Length > 0);
        }

        /// <summary>직접 정한 주소 목록(쉼표나 빈칸으로 나뉜다). 없으면 빈 배열, 읽을 수 없는 주소가 있으면 예외.</summary>
        internal static string[] ParseNameServers(string text, AddressFamily family) =>
            text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == family
                    ? ip.ToString() : throw new InvalidOperationException("unreadable dns server"))
                .ToArray();

        /// <summary>정책이 정한 값은 원래 값이 아니고 바꿔도 소용없으므로 읽지 못한 것으로 본다.</summary>
        public string ReadAutoTuning()
        {
            var tuning = CimReader.AutoTuning();
            if (tuning.ByPolicy || tuning.Level == "unknown") throw new InvalidOperationException("auto-tuning level unreadable");
            return tuning.Level;
        }

        /// <summary>정책이 정한 값이면 예외(ReadAutoTuning과 같은 이유).</summary>
        public int? ReadSharingMode()
        {
            if (PcStateProbe.IsSharingByPolicy()) throw new InvalidOperationException("sharing mode set by policy");
            return CimReader.SharingMode();
        }

        public bool ReadProxyEnabled() => PcStateProbe.ReadProxy().Enabled;
        public string ReadProxyServer() => PcStateProbe.ReadProxy().Server;

        public Task<bool> IsOnlineAsync() => OnlineCheck.IsOnlineAsync();

        public void Apply(FixOp op)
        {
            // 명령에는 해석을 거친 값만 들어가게 한다
            var safe = SettingChange.BeforeAnyChange(() => FixOp.TryParse(op.Encode()) ?? throw new ArgumentException("invalid operation", nameof(op)));
            switch (safe)
            {
                case SetDnsCandidate c: ApplyDns(c.AdapterId, before => RestoreDns.Expected(c, before, IsIpv6Enabled(c.AdapterId))); break;
                case RestoreDns d: ApplyDns(d.AdapterId, _ => d); break;
                default:
                    var original = SettingChange.BeforeAnyChange(() => safe.Current(this));
                    SettingChange.Run(() => Write(safe), () => safe.IsCurrent(this), () => Write(original), () => original.IsCurrent(this), StateCheck.Real());
                    break;
            }
        }

        void ApplyDns(string id, Func<DnsConfig, RestoreDns> targetFor)
        {
            int index = SettingChange.BeforeAnyChange(() => InterfaceIndex(id));
            DnsChange.Run(index, targetFor, () => ReadDns(id), Netsh.Run, StateCheck.Real());
        }

        static void Write(FixOp op)
        {
            switch (op)
            {
                case SetAutoTuning a: Netsh.Run(AutoTuningArguments(a.Level)); break;
                case SetUpdateSharing u: WriteSharingMode((byte)u.Mode); break;
                case SetProxyEnabled p: WriteProxyEnabled(p.Enabled); break;
                default: throw new NotSupportedException();
            }
        }

        internal static string AutoTuningArguments(string level) => "int tcp set global autotuninglevel=" + level;

        static void WriteSharingMode(byte mode)
        {
            using (var config = SharingConfig())
            using (var arguments = SharingArguments(config, mode))
            using (var result = config.InvokeMethod("SetDownloadMode", arguments, new InvokeMethodOptions { Timeout = MethodLimit }))
            {
                uint code = Convert.ToUInt32(result["ReturnValue"], CultureInfo.InvariantCulture);
                if (code != 0) throw new InvalidOperationException($"SetDownloadMode failed with {code}");
            }
        }

        internal static ManagementClass SharingConfig() =>
            new ManagementClass(new ManagementScope(CimReader.DeliveryOptimization), new ManagementPath("MSFT_DeliveryOptimizationConfig"), null);

        internal static ManagementBaseObject SharingArguments(ManagementClass config, byte mode)
        {
            var arguments = config.GetMethodParameters("SetDownloadMode");
            arguments["downloadMode"] = mode;
            return arguments;
        }

        /// <summary>ProxyEnable만 바꾼다. 알림이 실패해도 값은 바뀌었고 새로 여는 프로그램부터 쓰이므로 오류로 보지 않는다.</summary>
        static void WriteProxyEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(PcStateProbe.UserInternetSettings, writable: true)
                ?? throw new InvalidOperationException("internet settings not found"))
                key.SetValue("ProxyEnable", enabled ? 1 : 0, RegistryValueKind.DWord);
            InternetSetOption(IntPtr.Zero, SettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, Refresh, IntPtr.Zero, 0);
        }

        static NetworkInterface? Find(string id) =>
            NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>번호는 다시 켜거나 다시 꽂으면 바뀌므로 저장하지 않고 쓸 때마다 Id로 찾는다.</summary>
        internal static int InterfaceIndex(string id) =>
            AdapterProbe.InterfaceIndex(Find(id) ?? throw new InvalidOperationException("adapter not found"));

        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool InternetSetOption(IntPtr internet, int option, IntPtr buffer, int length);
    }
}
