using System;
using System.Linq;
using System.Net;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class AdapterProbeTests
    {
        static Nic Ethernet(int index, uint metric = 25, bool up = true, string? gateway = "192.0.2.1") =>
            new Nic(index, "{eth" + index + "}", "Realtek PCIe GbE", 6, true, 1_000_000_000, up, gateway, metric);
        static readonly Nic Warp = new Nic(9, "{vpn}", "Cloudflare WARP Interface Tunnel", 53, false, 0, true, null, 5);
        static readonly Nic HyperV = new Nic(8, "{hv}", "Hyper-V Virtual Ethernet Adapter", 6, false, 10_000_000_000, true, "192.0.2.1", 15);

        static (string? Id, bool Vpn) Pick(Nic? best, params Nic[] all)
        {
            var (a, vpn) = AdapterProbe.Choose(best, all);
            return (a?.Id, vpn);
        }

        [Fact] public void Uses_the_best_route_adapter() => Assert.Equal(("{eth2}", false), Pick(Ethernet(2), Ethernet(1, 5), Ethernet(2)));
        [Fact] public void Hyper_v_switch_is_not_a_vpn() => Assert.Equal(("{hv}", false), Pick(HyperV, Ethernet(1), HyperV));
        [Fact] public void Behind_a_vpn_uses_the_physical_adapter() => Assert.Equal(("{eth1}", true), Pick(Warp, Warp, HyperV, Ethernet(1)));
        [Fact] public void Behind_a_vpn_prefers_the_lowest_metric() => Assert.Equal(("{eth2}", true), Pick(Warp, Warp, Ethernet(1, 50), Ethernet(2, 25)));
        [Fact] public void Behind_a_vpn_falls_back_to_the_hyper_v_switch() => Assert.Equal(("{hv}", true), Pick(Warp, Warp, Team(4, 1), Ethernet(1, gateway: null), HyperV));
        [Fact] public void Behind_a_vpn_falls_back_to_another_adapter_last() => Assert.Equal(("{team}", true), Pick(Warp, Warp, Ethernet(1, gateway: null), Team(4, 50)));
        [Fact] public void Behind_a_vpn_never_picks_another_vpn() => Assert.Equal(((string?)null, true), Pick(Warp, Warp, Warp with { Index = 10, Gateway = "192.0.2.1" }));
        [Fact] public void Team_is_not_a_vpn() => Assert.Equal(("{team}", false), Pick(Team(4, 50), Team(4, 50), Ethernet(1, gateway: null)));
        [Fact] public void Pppoe_is_the_active_adapter() => Assert.Equal(("{ppp}", false), Pick(Ppp("PPPoE"), Ppp("PPPoE"), Ethernet(1, gateway: null)));
        [Fact] public void Other_ppp_is_a_vpn() => Assert.Equal(("{eth1}", true), Pick(Ppp("vpn"), Ppp("vpn"), Ethernet(1)));

        static Nic Team(int index, uint metric) => new Nic(index, "{team}", "Microsoft Network Adapter Multiplexor Driver", 6, false, 2_000_000_000, true, "192.0.2.1", metric);
        static Nic Ppp(string device) => new Nic(30, "{ppp}", "내 연결", 23, false, 0, true, null, 1, device);

        static readonly Guid WiredId = new Guid("00000000-0000-0000-0000-0000000000aa"), WifiId = new Guid("00000000-0000-0000-0000-0000000000bb");
        static readonly LinkRow Wired = new LinkRow(WiredId, 6, 1_000_000_000, true, false, true);
        static readonly LinkRow Wifi = new LinkRow(WifiId, 71, 400_000_000, true, false, true);
        static readonly LinkRow VirtualSwitch = new LinkRow(Guid.NewGuid(), 6, 10_000_000_000, false, false, true);
        const string WiredLink = "{00000000-0000-0000-0000-0000000000AA}", WifiLink = "{00000000-0000-0000-0000-0000000000BB}";

        static (bool Wifi, double Mbps, string? Link) Link(Nic active, params LinkRow[] links)
        {
            var c = AdapterProbe.Describe(active, links, new DnsConfig(new string[0], new string[0], false, false, false), false);
            Assert.Equal(active.Id, c.Adapter!.Id);
            Assert.Equal(active.Gateway, c.Adapter.Gateway);
            Assert.Equal(active.Index, c.Index);
            return (c.Adapter.IsWifi, c.Adapter.LinkMbps, c.LinkId);
        }

        [Fact]
        public void Hyper_v_switch_reports_the_only_real_link()
        {
            // 외부 스위치에 묶인 유선 어댑터는 어댑터 목록에는 없고 이 표에만 있다
            Assert.Equal((false, 1000, WiredLink), Link(HyperV, VirtualSwitch, Wired, Wifi with { IsUp = false }));
            Assert.Equal((true, 400, WifiLink), Link(HyperV, VirtualSwitch, Wifi));
        }

        [Fact]
        public void Hyper_v_switch_with_an_unclear_link_is_unknown()
        {
            Assert.Equal((false, 0, null), Link(HyperV, VirtualSwitch, Wired, Wifi));
            Assert.Equal((false, 0, null), Link(HyperV, VirtualSwitch));
            Assert.Equal((false, 0, null), Link(HyperV)); // 표를 읽지 못함
        }

        [Fact]
        public void Filter_and_duplicate_rows_are_not_separate_links()
        {
            var filter = new LinkRow(Guid.NewGuid(), 6, 1_000_000_000, true, true, true);
            Assert.Equal(Wired, AdapterProbe.RealLink(new[] { filter, Wired, filter with { Id = WiredId }, Wired }));
            Assert.Null(AdapterProbe.RealLink(new[] { filter }));
        }

        [Fact]
        public void Unreadable_best_route_gives_no_adapter_but_a_missing_route_uses_the_physical_one()
        {
            var all = new[] { Ethernet(1) };
            Assert.Equal(((Nic?)null, false), AdapterProbe.Choose(() => throw new InvalidOperationException(), all));
            Assert.Equal((all[0], false), AdapterProbe.Choose(() => null, all));
        }

        [Theory]
        [InlineData(1231, true)]  // ERROR_NETWORK_UNREACHABLE
        [InlineData(1232, true)]  // ERROR_HOST_UNREACHABLE
        [InlineData(1168, true)]  // ERROR_NOT_FOUND
        [InlineData(5, false)]
        [InlineData(1003, false)] // ERROR_CAN_NOT_COMPLETE
        public void Only_these_errors_mean_there_is_no_route(int error, bool expected) => Assert.Equal(expected, AdapterProbe.IsNoRoute(error));

        [Fact] public void Other_adapters_report_their_own_link() => Assert.Equal((false, 1000, "{eth1}"), Link(Ethernet(1), Wifi));
        [Fact] public void Vpn_is_seen_even_when_it_is_not_listed() => Assert.Equal(("{eth1}", true), Pick(Warp, Ethernet(1)));
        [Fact] public void Without_a_route_uses_the_physical_adapter_with_a_gateway() => Assert.Equal(("{eth3}", false), Pick(null, Ethernet(1, gateway: null), Ethernet(2, up: false), Warp, Ethernet(3)));
        [Fact] public void Without_a_route_or_gateway_there_is_no_adapter() => Assert.Equal(((string?)null, false), Pick(null, Ethernet(1, gateway: null), HyperV));

        [Fact]
        public void Loopback_route_is_not_a_route() =>
            Assert.Equal(("{eth1}", false), Pick(new Nic(1, "{lo}", "Software Loopback Interface 1", 24, false, 0, true, null, 0), Ethernet(1)));

        [Fact]
        public void Dns_drops_windows_default_ipv6_servers_and_keeps_zone_ids()
        {
            var (v4, v6) = AdapterProbe.SplitDns(new[]
            {
                "192.0.2.53", "fec0:0:0:ffff::1%1", "fec0:0:0:ffff::2", "fec0:0:0:ffff::3%1", "fe80::1%12", "2001:db8::53", "192.0.2.53",
            }.Select(IPAddress.Parse));
            Assert.Equal(new[] { "192.0.2.53" }, v4);
            Assert.Equal(new[] { "fe80::1%12", "2001:db8::53" }, v6);
        }

        /// <summary>윈도우 11 설정 앱에서 와이파이마다 정한 DNS는 어댑터의 값이 아니라 그 옆의 ProfileNameServer에 있다.</summary>
        [Theory]
        [InlineData("", "", "", "", false, false, false)]
        [InlineData("192.0.2.1", "", "", "2001:db8::1", true, true, false)]
        [InlineData("", "192.0.2.1", "", "", true, false, true)]
        [InlineData("", "", "2001:db8::1", "", false, true, true)]
        [InlineData("192.0.2.1", "192.0.2.1", " ", "", true, false, true)]
        [InlineData("?", "", "", "", true, false, false)]
        [InlineData("", "?", "", "", true, false, true)]
        [InlineData("", "", "?", "", false, true, true)]
        public void Dns_set_for_the_adapter_or_its_network_profile_is_manual(string v4, string v4Profile, string v6Profile, string v6, bool isV4, bool isV6, bool perProfile)
        {
            string Read(string service, string name)
            {
                string text = (service, name) switch
                {
                    ("Tcpip", "NameServer") => v4, ("Tcpip", "ProfileNameServer") => v4Profile,
                    ("Tcpip6", "NameServer") => v6, ("Tcpip6", "ProfileNameServer") => v6Profile, _ => throw new ArgumentException(name),
                };
                return text == "?" ? throw new UnauthorizedAccessException() : text;
            }
            Assert.Equal((isV4, isV6, perProfile), AdapterProbe.Manual(Read));
        }

        [Theory]
        [InlineData(1_000_000_000UL, 1000)]
        [InlineData(2_500_000_000UL, 2500)]
        [InlineData(0UL, 0)]
        [InlineData(ulong.MaxValue, 0)] // 윈도우가 모른다고 알리는 값
        public void Link_speed(ulong bits, double mbps) => Assert.Equal(mbps, AdapterProbe.LinkMbps(bits));

        [Fact]
        public void Only_a_real_wireless_device_counts_as_wifi()
        {
            Assert.True(AdapterProbe.HasWifi(new[] { Wired, Wifi }));
            Assert.True(AdapterProbe.HasWifi(new[] { Wired, Wifi with { IsUp = false } })); // 꺼 두었어도 검사 전에 켤 수 있다
            Assert.False(AdapterProbe.HasWifi(new[] { Wired, VirtualSwitch, Wifi with { IsHardware = false }, Wifi with { IsFilter = true } }));
            Assert.False(AdapterProbe.HasWifi(new LinkRow[0]));
        }

        [Fact] public void Native_row_has_the_documented_size() => Assert.Equal(1352, AdapterProbe.RowSize);

        [Fact] public void Ras_layout_is_packed_to_four_bytes() => Assert.Equal((1388, 526), RasReader.Layout);
    }
}
