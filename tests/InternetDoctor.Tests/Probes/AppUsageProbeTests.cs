using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class AppUsageProbeTests
    {
        const ulong Mb = 1_000_000 / 8; // 1초에 1Mbps
        static readonly IPAddress Here = IPAddress.Parse("192.0.2.1"), HereV6 = IPAddress.Parse("2001:db8::1"), Elsewhere = IPAddress.Parse("198.51.100.1");
        static readonly IPAddress[] Adapter = { Here, HereV6, IPAddress.Parse("fe80::1%12") };

        static IReadOnlyList<AppUsage> Top(ulong adapter, params AppTraffic[] traffic) => AppUsageProbe.Top(traffic, Adapter, 1000, 1000 + adapter, 5);

        [Fact]
        public void Adds_connections_of_one_app_and_keeps_the_top_three() =>
            Assert.Equal(new[] { new AppUsage("b", 6), new AppUsage("a", 5), new AppUsage("d", 2) }, Top(80 * Mb,
                new AppTraffic("a", Here, 0, 10 * Mb), new AppTraffic("b", Here, 7, 7 + 30 * Mb), new AppTraffic("c", Here, 0, 5 * Mb),
                new AppTraffic("A", Here, 5, 5 + 15 * Mb), new AppTraffic("d", Here, 0, 10 * Mb)));

        [Fact]
        public void Closed_reset_and_unnamed_connections_are_skipped() =>
            Assert.Equal(new[] { new AppUsage("a", 2) }, Top(10 * Mb,
                new AppTraffic("a", Here, 0, 10 * Mb), new AppTraffic("a", Here, 50, null), new AppTraffic("b", Here, 50 * Mb, 1), new AppTraffic(null, Here, 0, 10 * Mb)));

        [Theory]
        [InlineData(20, true)]
        [InlineData(21, false)]
        public void Less_than_half_of_the_total_names_nobody(int adapter, bool named) =>
            Assert.Equal(named, Top((ulong)adapter * Mb, new AppTraffic("a", Here, 0, 10 * Mb)).Any());

        /// <summary>절반은 화면에 보일 세 개가 아니라 이름을 아는 앱 전체로 잰다.</summary>
        [Fact]
        public void Half_counts_every_named_app() =>
            Assert.Equal(3, Top(100 * Mb, Enumerable.Range(0, 10).Select(i => new AppTraffic("app" + i, Here, 0, 5 * Mb)).ToArray()).Count);

        [Fact]
        public void Nothing_is_named_without_usable_numbers()
        {
            Assert.Empty(Top(0));
            Assert.Empty(Top(0, new AppTraffic("a", Here, 5, 5)));
            Assert.Empty(AppUsageProbe.Top(new[] { new AppTraffic("a", Here, 0, 10) }, Adapter, 100, 50, 5)); // 어댑터 값이 초기화됨
            Assert.Empty(AppUsageProbe.Top(new[] { new AppTraffic("a", Here, 0, 10) }, Adapter, 0, 10, 0));
        }

        [Fact]
        public void Idle_apps_are_not_listed() =>
            Assert.Equal(new[] { "a" }, Top(10 * Mb, new AppTraffic("a", Here, 0, 10 * Mb), new AppTraffic("idle", Here, 5, 5)).Select(a => a.Name));

        /// <summary>다른 어댑터(VPN 등)로 나간 연결을 이 어댑터 사용량의 주인으로 말하면 안 된다.</summary>
        [Fact]
        public void Only_connections_on_the_measured_adapter_count() =>
            Assert.Equal(new[] { "v4", "v6", "link" }, Top(30 * Mb,
                new AppTraffic("other", Elsewhere, 0, 90 * Mb), new AppTraffic("other6", IPAddress.Parse("2001:db8::2"), 0, 90 * Mb),
                new AppTraffic("v4", Here, 0, 12 * Mb), new AppTraffic("v6", HereV6, 0, 10 * Mb),
                new AppTraffic("link", IPAddress.Parse("fe80::1"), 0, 8 * Mb)).Select(a => a.Name));

        [Fact]
        public void Nothing_is_named_when_every_connection_uses_another_adapter() =>
            Assert.Empty(Top(10 * Mb, new AppTraffic("vpn app", Elsewhere, 0, 10 * Mb)));

        // ---- 수집을 켜고 끄기 ----

        sealed class FakeStats : ITcpStats
        {
            public readonly Dictionary<int, TcpReading?> Readings = new Dictionary<int, TcpReading?>();
            public readonly List<(int Pid, bool On)> Switched = new List<(int, bool)>();
            public int Error;

            public IReadOnlyList<TcpConnection> Connections() => Readings.Keys.Select(p => new TcpConnection(p, new Tcp4Row { LocalAddress = BitConverter.ToUInt32(Here.GetAddressBytes(), 0) }, null)).ToList();
            public TcpReading? Read(TcpConnection c) => Readings[c.Pid];

            public int SetCollecting(TcpConnection c, bool on)
            {
                Switched.Add((c.Pid, on));
                if (Error == 0 && Readings[c.Pid] is TcpReading r) Readings[c.Pid] = r with { Collecting = on };
                return Error;
            }
        }

        readonly FakeStats _stats = new FakeStats();
        ulong _adapter;
        TimeSpan _now;

        Task<IReadOnlyList<AppUsage>> Measure(Action duringWait) => AppUsageProbe.MeasureAsync(_stats, Adapter, () => _adapter, pid => "app" + pid,
            t => { _now += t; duringWait(); return Task.CompletedTask; }, () => _now);

        [Fact]
        public async Task Measures_five_seconds_and_turns_off_only_what_it_turned_on()
        {
            _stats.Readings[1] = new TcpReading(false, 100);
            _stats.Readings[2] = new TcpReading(true, 100); // 다른 프로그램이 켜 둠
            _stats.Readings[3] = null;
            var apps = await Measure(() =>
            {
                _adapter += 40 * Mb;
                _stats.Readings[1] = new TcpReading(true, 100 + 25 * Mb);
                _stats.Readings[2] = new TcpReading(true, 100 + 5 * Mb);
            });
            Assert.Equal(TimeSpan.FromSeconds(5), _now);
            Assert.Equal(new[] { new AppUsage("app1", 5), new AppUsage("app2", 1) }, apps);
            Assert.Equal(new[] { (1, true), (1, false) }, _stats.Switched);
        }

        /// <summary>수집이 꺼진 동안의 숫자는 뜻이 없다.</summary>
        [Fact]
        public async Task Reading_after_collection_was_turned_off_elsewhere_is_skipped()
        {
            _stats.Readings[1] = new TcpReading(false, 0);
            Assert.Empty(await Measure(() => { _adapter += Mb; _stats.Readings[1] = new TcpReading(false, Mb); }));
            Assert.Equal(TimeSpan.FromSeconds(5), _now);
        }

        [Fact]
        public async Task Collection_is_turned_off_when_the_measuring_fails()
        {
            _stats.Readings[1] = new TcpReading(false, 0);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Measure(() => throw new InvalidOperationException()));
            Assert.Equal(new[] { (1, true), (1, false) }, _stats.Switched);
        }

        [Fact]
        public async Task Without_permission_it_returns_nothing_and_does_not_wait()
        {
            _stats.Error = 5;
            _stats.Readings[1] = new TcpReading(false, 0);
            Assert.Empty(await Measure(() => { }));
            Assert.Equal(TimeSpan.Zero, _now);
            Assert.Equal(new[] { (1, true) }, _stats.Switched);
        }

        // ---- 네이티브 모양 ----

        static int Offset<T>(string field) => Marshal.OffsetOf<T>(field).ToInt32();

        [Fact]
        public void Native_layouts_match_the_documented_definitions()
        {
            Assert.Equal((20, 24, 52, 56, 96), (Marshal.SizeOf<Tcp4Row>(), Marshal.SizeOf<Tcp4OwnerRow>(), Marshal.SizeOf<Tcp6Row>(),
                Marshal.SizeOf<Tcp6OwnerRow>(), Marshal.SizeOf<TcpDataCounters>()));
            Assert.Equal((0, 4, 20, 24, 28, 44, 48), (Offset<Tcp6Row>("State"), Offset<Tcp6Row>("LocalAddress"), Offset<Tcp6Row>("LocalScope"),
                Offset<Tcp6Row>("LocalPort"), Offset<Tcp6Row>("RemoteAddress"), Offset<Tcp6Row>("RemoteScope"), Offset<Tcp6Row>("RemotePort")));
            Assert.Equal((0, 16, 20, 24, 40, 44, 48), (Offset<Tcp6OwnerRow>("LocalAddress"), Offset<Tcp6OwnerRow>("LocalScope"), Offset<Tcp6OwnerRow>("LocalPort"),
                Offset<Tcp6OwnerRow>("RemoteAddress"), Offset<Tcp6OwnerRow>("RemoteScope"), Offset<Tcp6OwnerRow>("RemotePort"), Offset<Tcp6OwnerRow>("State")));
            Assert.Equal((0, 16, 48, 72, 80, 88), (Offset<TcpDataCounters>("DataBytesOut"), Offset<TcpDataCounters>("DataBytesIn"), Offset<TcpDataCounters>("SoftErrors"),
                Offset<TcpDataCounters>("ThruBytesAcked"), Offset<TcpDataCounters>("RcvNxt"), Offset<TcpDataCounters>("ThruBytesReceived")));
        }

        [Theory]
        [InlineData("192.0.2.1", "198.51.100.1", true)]
        [InlineData("127.0.0.1", "127.0.0.1", false)]
        [InlineData("192.0.2.1", "192.0.2.1", false)]
        [InlineData("::1", "::1", false)]
        [InlineData("::ffff:127.0.0.1", "::ffff:127.0.0.1", false)]
        [InlineData("2001:db8::1", "2001:db8::2", true)]
        public void Traffic_inside_this_pc_is_not_counted(string local, string remote, bool counted) =>
            Assert.Equal(counted, TcpStats.IsRemote(IPAddress.Parse(local), IPAddress.Parse(remote)));
    }
}
