using System.Linq;
using System.Net;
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
        [Fact] public void Vpn_without_a_physical_adapter() => Assert.Equal(((string?)null, true), Pick(Warp, Warp, HyperV));
        [Fact] public void Vpn_is_seen_even_when_it_is_not_listed() => Assert.Equal(("{eth1}", true), Pick(Warp, Ethernet(1)));
        [Fact] public void Without_a_route_uses_the_physical_adapter_with_a_gateway() => Assert.Equal(("{eth3}", false), Pick(null, Ethernet(1, gateway: null), Ethernet(2, up: false), Warp, Ethernet(3)));
        [Fact] public void Without_a_route_or_gateway_there_is_no_adapter() => Assert.Equal(((string?)null, false), Pick(null, Ethernet(1, gateway: null), HyperV));

        [Fact]
        public void Loopback_route_is_not_a_route() =>
            Assert.Equal(("{eth1}", false), Pick(new Nic(1, "{lo}", "Software Loopback Interface 1", 24, false, 0, true, null, 0), Ethernet(1)));

        [Fact]
        public void Dns_drops_windows_default_ipv6_servers_and_zone_ids()
        {
            var (v4, v6) = AdapterProbe.SplitDns(new[]
            {
                "192.0.2.53", "fec0:0:0:ffff::1%1", "fec0:0:0:ffff::2", "fec0:0:0:ffff::3%1", "fe80::1%12", "2001:db8::53", "192.0.2.53",
            }.Select(IPAddress.Parse));
            Assert.Equal(new[] { "192.0.2.53" }, v4);
            Assert.Equal(new[] { "fe80::1", "2001:db8::53" }, v6);
        }

        [Theory]
        [InlineData(1_000_000_000UL, 1000)]
        [InlineData(2_500_000_000UL, 2500)]
        [InlineData(0UL, 0)]
        [InlineData(ulong.MaxValue, 0)] // 윈도우가 모른다고 알리는 값
        public void Link_speed(ulong bits, double mbps) => Assert.Equal(mbps, AdapterProbe.LinkMbps(bits));

        [Fact] public void Native_row_has_the_documented_size() => Assert.Equal(1352, AdapterProbe.RowSize);
    }
}
