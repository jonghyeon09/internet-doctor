using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using InternetDoctor.Model;
using Microsoft.Win32;

namespace InternetDoctor.Probes
{
    /// <summary>값을 읽는 곳. 기본은 이 PC이고 시험에서는 바꿔 넣는다. 각각 실패할 수 있다.</summary>
    internal sealed class PcSources
    {
        public Func<AdapterChoice> Adapter = AdapterProbe.Read;
        public Func<string, bool> SupportsGigabit = CimReader.SupportsGigabit;
        public Func<string, WifiInfo> Wifi = WifiProbe.Read;
        public Func<int, ulong> AdapterBytes = AdapterProbe.Bytes;
        public Func<(bool Enabled, string Server)> Proxy = PcStateProbe.ReadProxy;
        public Func<bool> ProxyByPolicy = PcStateProbe.IsProxyByPolicy;
        public Func<AutoTuningInfo> AutoTuning = CimReader.AutoTuning;
        public Func<IReadOnlyDictionary<string, PeerUpload>> PeerUploads = CimReader.PeerUploads;
        public Func<int?> SharingMode = CimReader.SharingMode;
        public Func<bool> SharingByPolicy = PcStateProbe.IsSharingByPolicy;
        public Func<bool> IsLaptop = PcStateProbe.HasBattery;
        public IReadOnlyList<Func<bool>> ManagedChecks = ManagedPcProbe.Checks;
        public Func<string, IPAddress[]> Resolve = Dns.GetHostAddresses;
        public Func<bool> IsMetered = NetworkCostProbe.IsMetered;
        public TimeSpan Window = TimeSpan.FromSeconds(5);
    }

    internal static class PcStateProbe
    {
        const int ProxyLimitMs = 2000;
        const string ControlName = "www.microsoft.com";
        const string InternetSettings = @"Microsoft\Windows\CurrentVersion\Internet Settings";
        internal const string UserInternetSettings = @"Software\" + InternetSettings;

        public static Task<PcState> ReadAsync(CancellationToken ct) => ReadAsync(new PcSources(), ct);

        internal static async Task<PcState> ReadAsync(PcSources s, CancellationToken ct)
        {
            var choice = await SafeRead.RunAsync(s.Adapter, AdapterChoice.None, ct).ConfigureAwait(false);
            var adapter = choice.Adapter;

            // 고쳐도 되는지를 정하는 값은 읽지 못하면 고치지 않는 쪽(true)으로 둔다
            var gigabit = choice.LinkId == null ? Task.FromResult(false) : SafeRead.RunAsync(() => s.SupportsGigabit(choice.LinkId!), false, ct);
            var wifi = adapter?.IsWifi == true
                ? SafeRead.RunAsync<WifiInfo?>(() => s.Wifi(choice.LinkId!), new WifiInfo(null, null, false), ct)
                : Task.FromResult<WifiInfo?>(null);
            var usage = adapter == null ? Task.FromResult<double?>(null) : MeasureUsageAsync(() => s.AdapterBytes(choice.Index), s.Window, ct);
            var upload = MeasureUploadAsync(s.PeerUploads, s.Window, ct);
            var proxy = ReadProxyAsync(s, ct);
            var tuning = SafeRead.RunAsync(s.AutoTuning, new AutoTuningInfo("unknown", true), ct);
            var mode = SafeRead.RunAsync(s.SharingMode, null, ct);
            var sharingPolicy = SafeRead.RunAsync(s.SharingByPolicy, true, ct);
            var laptop = SafeRead.RunAsync(s.IsLaptop, true, ct);
            var managed = Task.WhenAll(s.ManagedChecks.Select(check => SafeRead.RunAsync(check, true, ct)));
            var metered = SafeRead.RunAsync(s.IsMetered, true, ct);
            await Task.WhenAll(gigabit, wifi, usage, upload, proxy, tuning, mode, sharingPolicy, laptop, managed, metered).ConfigureAwait(false);

            return new PcState(
                adapter == null ? null : adapter with { SupportsGigabit = gigabit.Result },
                laptop.Result, managed.Result.Any(m => m), metered.Result, choice.VpnActive, proxy.Result, tuning.Result,
                new UpdateSharing(upload.Result, mode.Result, sharingPolicy.Result), usage.Result, wifi.Result);
        }

        internal const string HyperVSwitch = "Hyper-V Virtual Ethernet";
        const string TeamOrBridge = "Microsoft Network Adapter Multiplexor";

        /// <summary>PPP(23)와 터널(131), 그리고 하드웨어가 아닌 어댑터. Hyper-V 가상 스위치와 팀·브리지는 VPN이 아니다.
        /// PPP는 RAS 장치 종류가 PPPoE(통신사 접속)일 때만 VPN이 아니고, 종류를 모르면 VPN으로 본다.</summary>
        public static bool IsVpn(int ifType, bool isHardware, string description, string? rasDeviceType = null) =>
            ifType == 23 ? !string.Equals(rasDeviceType, "PPPoE", StringComparison.OrdinalIgnoreCase)
            : ifType == 131 || (!isHardware
                && !description.StartsWith(HyperVSwitch, StringComparison.OrdinalIgnoreCase)
                && !description.StartsWith(TeamOrBridge, StringComparison.OrdinalIgnoreCase));

        static async Task<double?> MeasureUsageAsync(Func<ulong> bytes, TimeSpan window, CancellationToken ct)
        {
            var (before, after, seconds) = await SampleTwiceAsync<ulong?>(() => bytes(), window, ct).ConfigureAwait(false);
            return before is ulong b && after is ulong a ? UsageMbps(b, a, seconds) : null;
        }

        static async Task<double?> MeasureUploadAsync(Func<IReadOnlyDictionary<string, PeerUpload>> read, TimeSpan window, CancellationToken ct)
        {
            var (before, after, seconds) = await SampleTwiceAsync<IReadOnlyDictionary<string, PeerUpload>?>(read, window, ct).ConfigureAwait(false);
            return before == null || after == null ? null : UploadMbps(before, after, seconds);
        }

        static async Task<(T? Before, T? After, double Seconds)> SampleTwiceAsync<T>(Func<T> read, TimeSpan window, CancellationToken ct)
        {
            var before = await SafeRead.RunAsync<T?>(() => read(), default, ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            await Task.Delay(window, ct).ConfigureAwait(false);
            var after = await SafeRead.RunAsync<T?>(() => read(), default, ct).ConfigureAwait(false);
            return (before, after, sw.Elapsed.TotalSeconds);
        }

        /// <summary>카운터가 줄었으면(초기화) 알 수 없으므로 null.</summary>
        internal static double? UsageMbps(ulong before, ulong after, double seconds) =>
            after < before || seconds <= 0 ? null : (after - before) * 8.0 / 1_000_000 / seconds;

        /// <summary>두 번 모두 같은 행 수로 보인 파일의 증가량만 더한다. 나타나거나 사라졌거나 행 수가 달라진 파일의 값은 예전부터 쌓인 것일 수 있다.
        /// 그런 파일에 보낸 양이 있으면, 확인된 양만으로 이미 기준을 넘지 않는 한 알 수 없다(null). 줄어든 파일이 있어도(초기화) null.</summary>
        internal static double? UploadMbps(IReadOnlyDictionary<string, PeerUpload> before, IReadOnlyDictionary<string, PeerUpload> after, double seconds)
        {
            if (seconds <= 0) return null;
            ulong sent = 0;
            bool unclear = false;
            foreach (var id in before.Keys.Union(after.Keys))
            {
                // 한쪽에 없는 파일은 행 0개, 0바이트다
                before.TryGetValue(id, out var old);
                after.TryGetValue(id, out var now);
                if (now.Rows != old.Rows)
                {
                    unclear |= now.Bytes > 0 || old.Bytes > 0;
                    continue;
                }
                if (now.Bytes < old.Bytes) return null;
                sent += now.Bytes - old.Bytes;
            }
            double mbps = sent * 8.0 / 1_000_000 / seconds;
            return unclear && mbps <= Thresholds.UploadMbps ? null : mbps;
        }

        static async Task<ProxyInfo> ReadProxyAsync(PcSources s, CancellationToken ct)
        {
            var (enabled, server) = await SafeRead.RunAsync(s.Proxy, (false, ""), ct).ConfigureAwait(false);
            bool byPolicy = await SafeRead.RunAsync(s.ProxyByPolicy, true, ct).ConfigureAwait(false);
            bool? reachable = null;
            if (enabled && ParseProxy(server) is (string host, int port))
                reachable = await IsReachableAsync(s.Resolve, host, port, ct).ConfigureAwait(false);
            return new ProxyInfo(enabled, server, reachable, byPolicy);
        }

        /// <summary>주소 중 하나라도 붙으면 true. 없는 이름이면 false, 이름을 물어보지 못했으면 null.</summary>
        static async Task<bool?> IsReachableAsync(Func<string, IPAddress[]> resolve, string host, int port, CancellationToken ct)
        {
            var addresses = await ResolveAsync(resolve, host, ct).ConfigureAwait(false);
            if (addresses == null) return null;
            if (addresses.Length == 0)
            {
                // 이름 풀이 자체가 안 될 때도 "없는 이름"이라는 답이 오므로, 다른 이름이 풀릴 때만 정말 없는 것으로 본다
                var control = await ResolveAsync(resolve, ControlName, ct).ConfigureAwait(false);
                return control?.Length > 0 ? false : (bool?)null;
            }
            var times = await Task.WhenAll(addresses.Select(a => TcpConnect.TimeAsync(a, port, ProxyLimitMs, ct))).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return times.Any(t => t.HasValue);
        }

        /// <summary>없는 이름이면 빈 배열, 물어보지 못했으면 null.</summary>
        static Task<IPAddress[]?> ResolveAsync(Func<string, IPAddress[]> resolve, string host, CancellationToken ct) =>
            SafeRead.RunAsync<IPAddress[]?>(() => Resolve(resolve, host), null, ct, TimeSpan.FromMilliseconds(ProxyLimitMs));

        static IPAddress[] Resolve(Func<string, IPAddress[]> resolve, string host)
        {
            try { return resolve(host); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.HostNotFound || e.SocketErrorCode == SocketError.NoData)
            {
                return new IPAddress[0];
            }
        }

        /// <summary>"주소:포트" 또는 "http=…;https=…". https, 공통, http, socks 순서로 고른다.</summary>
        public static (string host, int port)? ParseProxy(string proxyServer)
        {
            var entries = (proxyServer ?? "").Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Split(new[] { '=' }, 2))
                .Select(e => e.Length == 2 ? (Scheme: e[0].ToLowerInvariant(), Address: e[1]) : (Scheme: "", Address: e[0]))
                .ToList();
            foreach (var scheme in new[] { "https", "", "http", "socks" })
                foreach (var e in entries.Where(x => x.Scheme == scheme))
                    if (ParseAddress(e.Address, scheme == "socks" ? 1080 : 80) is (string, int) found) return found;
            return null;
        }

        static (string, int)? ParseAddress(string text, int defaultPort)
        {
            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) text = text.Substring(scheme + 3);
            text = text.TrimEnd('/');
            int colon = text.LastIndexOf(':');
            int port = defaultPort;
            if (colon > text.LastIndexOf(']')) // IPv6는 [::1]:8080 모양이다
            {
                if (!int.TryParse(text.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) return null;
                text = text.Substring(0, colon);
            }
            var host = text.Trim('[', ']');
            return host.Length == 0 ? null : (host, port);
        }

        internal static (bool Enabled, string Server) ReadProxy()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UserInternetSettings))
                return (Convert.ToInt32(key?.GetValue("ProxyEnable") ?? 0, CultureInfo.InvariantCulture) != 0, key?.GetValue("ProxyServer") as string ?? "");
        }

        internal static bool IsProxyByPolicy() =>
            new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser }.Any(hive => SafeRead.Value(() =>
                HasValue(hive, @"Software\Policies\" + InternetSettings, "ProxyEnable", "ProxyServer"), true));

        internal static bool IsSharingByPolicy() =>
            HasValue(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode");

        static bool HasValue(RegistryHive hive, string path, params string[] names)
        {
            using (var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (var key = root.OpenSubKey(path))
                return key != null && names.Any(n => key.GetValue(n) != null);
        }

        internal static bool HasBattery() => HasBattery(SystemInformation.PowerStatus.BatteryChargeStatus);

        internal static bool HasBattery(BatteryChargeStatus status)
        {
            if (status == BatteryChargeStatus.Unknown) throw new InvalidOperationException("battery state unreadable");
            return (status & BatteryChargeStatus.NoSystemBattery) == 0;
        }
    }
}
