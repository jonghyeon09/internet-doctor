using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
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
        public void IsVpn(int type, bool hardware, string description, bool expected) =>
            Assert.Equal(expected, PcStateProbe.IsVpn(type, hardware, description));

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
            Assert.Equal(8, PcStateProbe.UsageMbps(1_000_000, 6_000_000, 5), 6);
            Assert.Equal(0, PcStateProbe.UsageMbps(6_000_000, 1_000_000, 5)); // 카운터가 초기화됨
            Assert.Equal(0, PcStateProbe.UsageMbps(1, 2, 0));
        }

        static Dictionary<string, ulong> Files(params (string Id, ulong Bytes)[] files)
        {
            var d = new Dictionary<string, ulong>();
            foreach (var f in files) d[f.Id] = f.Bytes;
            return d;
        }

        [Fact]
        public void Upload_sums_the_increase_of_each_file() =>
            Assert.Equal(8, PcStateProbe.UploadMbps(Files(("a", 0), ("b", 10)), Files(("a", 2_000_000), ("b", 3_000_010)), 5)!.Value, 6);

        [Fact]
        public void Upload_ignores_files_that_vanished_or_appeared() =>
            Assert.Equal(8, PcStateProbe.UploadMbps(
                Files(("gone", 900_000_000), ("a", 0)), Files(("a", 5_000_000), ("back", 900_000_000)), 5)!.Value, 6);

        [Fact]
        public void Upload_is_zero_without_files_and_null_after_a_counter_reset()
        {
            Assert.Equal(0, PcStateProbe.UploadMbps(Files(), Files(), 5));
            Assert.Null(PcStateProbe.UploadMbps(Files(("a", 100), ("b", 0)), Files(("a", 50), ("b", 500)), 5));
        }

        static readonly DnsConfig NoDns = new DnsConfig(new string[0], new string[0], false, false, false);

        static AdapterChoice Choice(bool wifi = false, bool vpn = false) =>
            new AdapterChoice(new AdapterInfo("{id}", "nic", wifi, 1000, false, "192.0.2.1", NoDns), 7, vpn);

        static PcSources Healthy() => new PcSources
        {
            Adapter = () => Choice(),
            SupportsGigabit = _ => true,
            Wifi = _ => new WifiInfo(80, false, false),
            AdapterBytes = _ => 1000,
            Proxy = () => (false, ""),
            ProxyByPolicy = () => false,
            AutoTuning = () => new AutoTuningInfo("normal", false),
            PeerUploadBytes = () => Files(("a", 5)),
            SharingMode = () => 1,
            SharingByPolicy = () => false,
            IsLaptop = () => true,
            IsManaged = () => true,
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
            Assert.Equal("{id}", asked);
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
                PeerUploadBytes = Fail<IReadOnlyDictionary<string, ulong>>,
                SharingMode = Fail<int?>,
                SharingByPolicy = Fail<bool>,
                IsLaptop = Fail<bool>,
                IsManaged = Fail<bool>,
                IsMetered = Fail<bool>,
                Window = TimeSpan.FromMilliseconds(10),
            };
            var pc = await PcStateProbe.ReadAsync(s, CancellationToken.None);
            Assert.Equal(new PcState(null, false, false, false, false, new ProxyInfo(false, "", null, false),
                new AutoTuningInfo("unknown", false), new UpdateSharing(null, null, false), 0, null), pc);

            s.Adapter = () => Choice(wifi: true, vpn: true);
            pc = await PcStateProbe.ReadAsync(s, CancellationToken.None);
            Assert.True(pc.VpnActive);
            Assert.False(pc.Adapter!.SupportsGigabit);
            Assert.Equal(new WifiInfo(null, null, false), pc.Wifi);
            Assert.Equal(0, pc.UsageMbps);
        }

        [Fact]
        public async Task Upload_is_null_when_only_the_second_sample_fails()
        {
            int calls = 0;
            var s = Healthy();
            s.PeerUploadBytes = () => ++calls == 1 ? Files(("a", 5)) : Fail<IReadOnlyDictionary<string, ulong>>();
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
    }
}
