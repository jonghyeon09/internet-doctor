using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    // 멈춘 읽기를 버리는 시험이 ProbeTasks의 공용 목록을 쓰므로 핑 시험과 함께 돌지 않게 한다
    [Collection("Pings")]
    public class PcStateProbeTests
    {
        [Theory]
        [InlineData(6, false, "Hyper-V Virtual Ethernet Adapter", false)]
        [InlineData(6, false, "Hyper-V Virtual Ethernet Adapter #2", false)]
        [InlineData(6, true, "Realtek PCIe GbE", false)]
        [InlineData(71, true, "Intel Wi-Fi 6", false)]
        [InlineData(53, false, "WireGuard Tunnel", true)]
        [InlineData(23, false, "WAN Miniport (PPTP)", true)]
        [InlineData(131, true, "Some tunnel", true)]
        [InlineData(6, false, "Microsoft Network Adapter Multiplexor Driver", false)]
        [InlineData(6, false, "Microsoft Network Adapter Multiplexor Driver #2", false)]
        public void IsVpn(int type, bool hardware, string description, bool expected) =>
            Assert.Equal(expected, PcStateProbe.IsVpn(type, hardware, description));

        [Theory]
        [InlineData("PPPoE", false)]
        [InlineData("pppoe", false)]
        [InlineData("vpn", true)]
        [InlineData("modem", true)]
        [InlineData("", true)]
        [InlineData(null, true)]
        public void Ppp_is_a_vpn_unless_it_is_pppoe(string? device, bool expected) =>
            Assert.Equal(expected, PcStateProbe.IsVpn(23, false, "내 연결", device));

        [Theory]
        [InlineData("127.0.0.1:8080", "127.0.0.1", 8080)]
        [InlineData("http=a:80;https=b:443", "b", 443)]
        [InlineData("https=b:443;http=a:80", "b", 443)]
        [InlineData("http=a:81", "a", 81)]
        [InlineData("http://proxy:3128/", "proxy", 3128)]
        [InlineData("proxy", "proxy", 80)]
        [InlineData("socks=s:1081", "s", 1081)]
        [InlineData("[::1]:8080", "::1", 8080)]
        public void ParseProxy(string text, string host, int port) =>
            Assert.Equal((host, port), PcStateProbe.ParseProxy(text));

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData(":8080")]
        [InlineData("a:b")]
        [InlineData("a:0")]
        [InlineData("a:70000")]
        public void ParseProxy_returns_null_when_there_is_no_server(string text) =>
            Assert.Null(PcStateProbe.ParseProxy(text));

        [Fact]
        public void Usage_is_the_increase_in_megabits_per_second()
        {
            Assert.Equal(8, PcStateProbe.UsageMbps(1_000_000, 6_000_000, 5)!.Value, 6);
            Assert.Equal(0, PcStateProbe.UsageMbps(5, 5, 5));
            Assert.Null(PcStateProbe.UsageMbps(6_000_000, 1_000_000, 5)); // 카운터가 초기화됨
            Assert.Null(PcStateProbe.UsageMbps(1, 2, 0));
        }

        static Dictionary<string, PeerUpload> Files(params (string Id, ulong Bytes)[] files)
        {
            var d = new Dictionary<string, PeerUpload>();
            foreach (var f in files)
            {
                d.TryGetValue(f.Id, out var sum); // 같은 Id를 여러 번 주면 겹친 행이다
                d[f.Id] = new PeerUpload(sum.Rows + 1, sum.Bytes + f.Bytes);
            }
            return d;
        }

        [Fact]
        public void Upload_sums_the_increase_of_each_file() =>
            Assert.Equal(8, PcStateProbe.UploadMbps(Files(("a", 0), ("b", 10)), Files(("a", 2_000_000), ("b", 3_000_010)), 5)!.Value, 6);

        [Fact]
        public void Upload_with_a_file_that_vanished()
        {
            Assert.Equal(0.8, PcStateProbe.UploadMbps(Files(("gone", 0), ("a", 0)), Files(("a", 500_000)), 5)!.Value, 6);
            Assert.Null(PcStateProbe.UploadMbps(Files(("gone", 900_000_000), ("a", 0)), Files(("a", 500_000)), 5));
            Assert.Equal(8, PcStateProbe.UploadMbps(Files(("gone", 900_000_000), ("a", 0)), Files(("a", 5_000_000)), 5)!.Value, 6);
        }

        [Fact]
        public void Upload_with_a_new_file()
        {
            Assert.Equal(0, PcStateProbe.UploadMbps(Files(("a", 7)), Files(("a", 7), ("new", 0)), 5));
            Assert.Null(PcStateProbe.UploadMbps(Files(("a", 7)), Files(("a", 7), ("new", 900_000_000)), 5));
        }

        [Fact]
        public void Upload_with_a_duplicate_row_appearing_or_disappearing()
        {
            var one = Files(("a", 900_000_000));
            var two = Files(("a", 900_000_000), ("a", 900_000_000));
            Assert.Null(PcStateProbe.UploadMbps(one, two, 5));
            Assert.Null(PcStateProbe.UploadMbps(two, one, 5));
            Assert.Equal(0, PcStateProbe.UploadMbps(two, two, 5));
            Assert.Equal(0, PcStateProbe.UploadMbps(Files(("a", 0)), Files(("a", 0), ("a", 0)), 5));
            Assert.Null(PcStateProbe.UploadMbps(Files(("a", 5), ("a", 5)), Files(("a", 0)), 5));
        }

        [Fact]
        public void Upload_already_over_the_limit_is_kept_despite_an_incomparable_file()
        {
            // 확인되지 않은 파일이 있어도 확인된 양만으로 이미 기준(1Mbps)을 넘는다
            Assert.Equal(8, PcStateProbe.UploadMbps(Files(("a", 0)), Files(("a", 5_000_000), ("new", 1)), 5)!.Value, 6);
            Assert.Null(PcStateProbe.UploadMbps(Files(("a", 0)), Files(("a", 625_000), ("new", 1)), 5)); // 딱 1Mbps
        }

        [Fact]
        public void Upload_is_zero_without_files_and_null_after_a_counter_reset()
        {
            Assert.Equal(0, PcStateProbe.UploadMbps(Files(), Files(), 5));
            Assert.Null(PcStateProbe.UploadMbps(Files(("a", 100), ("b", 0)), Files(("a", 50), ("b", 500)), 5));
        }

        static readonly DnsConfig NoDns = new DnsConfig(new string[0], new string[0], false, false, false);

        static AdapterChoice Choice(bool wifi = false, bool vpn = false) =>
            new AdapterChoice(new AdapterInfo("{id}", "nic", wifi, 1000, false, "192.0.2.1", NoDns), 7, vpn, "{link}");

        static PcSources Healthy() => new PcSources
        {
            Adapter = () => Choice(),
            SupportsGigabit = _ => true,
            Wifi = _ => new WifiInfo(80, false, false),
            AdapterBytes = _ => 1000,
            Proxy = () => (false, ""),
            ProxyByPolicy = () => false,
            AutoTuning = () => new AutoTuningInfo("normal", false),
            PeerUploads = () => Files(("a", 5)),
            SharingMode = () => 1,
            SharingByPolicy = () => false,
            IsLaptop = () => true,
            ManagedChecks = new Func<bool>[] { () => false, () => true, () => false },
            IsMetered = () => true,
            Window = TimeSpan.FromMilliseconds(30),
        };

        static T Fail<T>() => throw new InvalidOperationException("source failed");

        [Fact]
        public async Task Reads_every_source()
        {
            var pc = await PcStateProbe.ReadAsync(Healthy(), CancellationToken.None);
            Assert.Equal("{id}", pc.Adapter!.Id);
            Assert.True(pc.Adapter.SupportsGigabit);
            Assert.True(pc.IsLaptop && pc.IsManaged && pc.IsMetered);
            Assert.False(pc.VpnActive);
            Assert.Equal("normal", pc.AutoTuning.Level);
            Assert.Equal(new UpdateSharing(0, 1, false), pc.Sharing);
            Assert.Null(pc.Wifi); // 유선이면 무선 정보를 싣지 않는다
        }

        [Fact]
        public async Task Wifi_is_read_for_the_active_adapter_only()
        {
            string? asked = null;
            var s = Healthy();
            s.Adapter = () => Choice(wifi: true);
            s.Wifi = id => { asked = id; return new WifiInfo(80, false, false); };
            var pc = await PcStateProbe.ReadAsync(s, CancellationToken.None);
            Assert.Equal("{link}", asked); // 가상 스위치 뒤의 실제 무선 어댑터
            Assert.Equal(80, pc.Wifi!.SignalPercent);
        }

        [Fact]
        public async Task Every_source_may_fail_without_failing_the_read()
        {
            var s = new PcSources
            {
                Adapter = Fail<AdapterChoice>,
                SupportsGigabit = _ => Fail<bool>(),
                Wifi = _ => Fail<WifiInfo>(),
                AdapterBytes = _ => Fail<ulong>(),
                Proxy = Fail<(bool, string)>,
                ProxyByPolicy = Fail<bool>,
                AutoTuning = Fail<AutoTuningInfo>,
                PeerUploads = Fail<IReadOnlyDictionary<string, PeerUpload>>,
                SharingMode = Fail<int?>,
                SharingByPolicy = Fail<bool>,
                IsLaptop = Fail<bool>,
                ManagedChecks = new Func<bool>[] { Fail<bool> },
                IsMetered = Fail<bool>,
                Window = TimeSpan.FromMilliseconds(10),
            };
            var pc = await PcStateProbe.ReadAsync(s, CancellationToken.None);
            Assert.Equal(new PcState(null, true, true, true, false, new ProxyInfo(false, "", null, true),
                new AutoTuningInfo("unknown", true), new UpdateSharing(null, null, true), null, null), pc);

            s.Adapter = () => Choice(wifi: true, vpn: true);
            pc = await PcStateProbe.ReadAsync(s, CancellationToken.None);
            Assert.True(pc.VpnActive);
            Assert.False(pc.Adapter!.SupportsGigabit);
            Assert.Equal(new WifiInfo(null, null, false), pc.Wifi);
            Assert.Null(pc.UsageMbps);
        }

        [Fact]
        public async Task Upload_is_null_when_only_the_second_sample_fails()
        {
            int calls = 0;
            var s = Healthy();
            s.PeerUploads = () => ++calls == 1 ? Files(("a", 5)) : Fail<IReadOnlyDictionary<string, PeerUpload>>();
            Assert.Null((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Sharing.UploadMbps);
            Assert.Equal(2, calls);
        }

        [Fact]
        public async Task Cancel_returns_promptly_while_a_source_hangs()
        {
            using (var release = new ManualResetEventSlim())
            using (var entered = new ManualResetEventSlim())
            {
                var s = Healthy();
                s.AutoTuning = () => { entered.Set(); release.Wait(); return new AutoTuningInfo("normal", false); };
                var cts = new CancellationTokenSource();
                var run = PcStateProbe.ReadAsync(s, cts.Token);
                Assert.True(entered.Wait(5000));
                var sw = Stopwatch.StartNew();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                Assert.True(sw.ElapsedMilliseconds < 1000, $"took {sw.ElapsedMilliseconds} ms");
                release.Set();
                Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            }
        }

        [Fact]
        public async Task Cancel_during_the_usage_window()
        {
            var s = Healthy();
            s.Window = TimeSpan.FromSeconds(30);
            var cts = new CancellationTokenSource(200);
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PcStateProbe.ReadAsync(s, cts.Token));
            Assert.True(sw.ElapsedMilliseconds < 3000);
        }

        [Fact]
        public async Task A_hanging_read_gives_unknown_after_its_limit()
        {
            using (var release = new ManualResetEventSlim())
            {
                int v = await SafeRead.RunAsync(() => { release.Wait(); return 1; }, -1, CancellationToken.None, TimeSpan.FromMilliseconds(100));
                Assert.Equal(-1, v);
                release.Set();
                Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            }
        }

        [Fact]
        public async Task Proxy_reachability()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var s = Healthy();
            try
            {
                s.Proxy = () => (true, "127.0.0.1:" + port);
                Assert.True((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
                s.Proxy = () => (true, "localhost:" + port); // ::1과 127.0.0.1 중 한쪽만 열려 있어도 된다
                Assert.True((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
            }
            finally { listener.Stop(); }

            s.Proxy = () => (true, "127.0.0.1:" + port);
            Assert.False((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
            s.Proxy = () => (true, "");
            Assert.Null((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
            s.Proxy = () => (false, "127.0.0.1:" + port); // 꺼져 있으면 연결해 보지 않는다
            Assert.Null((await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
        }

        [Theory]
        [InlineData("no,no,no", false)]
        [InlineData("no,fail,yes", true)]
        [InlineData("no,fail,no", true)]
        [InlineData("no,missing,no", false)]
        public async Task Managed_checks_are_independent(string results, bool expected)
        {
            Func<bool> Check(string r)
            {
                switch (r)
                {
                    case "yes": return () => true;
                    case "fail": return Fail<bool>;
                    case "missing": return () => ManagedPcProbe.IfSupported(() => throw new DllNotFoundException());
                    default: return () => false;
                }
            }
            var s = Healthy();
            s.ManagedChecks = results.Split(',').Select(Check).ToArray();
            Assert.Equal(expected, (await PcStateProbe.ReadAsync(s, CancellationToken.None)).IsManaged);
        }

        [Fact]
        public void Missing_entry_point_means_not_supported_but_other_failures_stay_failures()
        {
            Assert.False(ManagedPcProbe.IfSupported(() => throw new EntryPointNotFoundException()));
            Assert.Throws<InvalidOperationException>(() => ManagedPcProbe.IfSupported(Fail<bool>));
        }

        [Theory]
        [InlineData(0x0u, true)] // 윈도우도 모른다: 먼저 물어보는 쪽으로 둔다
        [InlineData(0x1u, false)]
        [InlineData(0x2u, true)]
        [InlineData(0x4u, true)]
        [InlineData(0x40001u, false)] // 제한 없음 + 로밍 표시
        [InlineData(0x10002u, true)]  // 정액 + 한도 초과 표시
        public void Metered(uint cost, bool expected) => Assert.Equal(expected, NetworkCostProbe.IsMetered(cost));

        [Theory]
        [InlineData(0, true)]
        [InlineData((int)BatteryChargeStatus.Charging, true)]
        [InlineData((int)BatteryChargeStatus.NoSystemBattery, false)]
        [InlineData((int)BatteryChargeStatus.Unknown, true)] // 읽지 못했으면 노트북일 수 있다고 본다
        public async Task Battery(int status, bool expected)
        {
            var s = Healthy();
            s.IsLaptop = () => PcStateProbe.HasBattery((BatteryChargeStatus)status);
            Assert.Equal(expected, (await PcStateProbe.ReadAsync(s, CancellationToken.None)).IsLaptop);
        }

        [Theory]
        [InlineData(true, false)]  // 다른 이름은 풀리므로 프록시 이름이 정말 없다
        [InlineData(false, null)]  // 이름 풀이 자체가 안 되므로 알 수 없다
        public async Task Proxy_name_not_found_needs_a_control_lookup(bool controlResolves, bool? expected)
        {
            var asked = new List<string>();
            var s = Healthy();
            s.Proxy = () => (true, "proxy.example:8080");
            s.Resolve = host =>
            {
                lock (asked) asked.Add(host);
                if (host == "www.microsoft.com" && controlResolves) return new[] { IPAddress.Loopback };
                throw new SocketException((int)SocketError.HostNotFound);
            };
            Assert.Equal(expected, (await PcStateProbe.ReadAsync(s, CancellationToken.None)).Proxy.Reachable);
            Assert.Equal(new[] { "proxy.example", "www.microsoft.com" }, asked);
        }
    }
}
