using System.Collections.Generic;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class RouteProbeTests
    {
        static (string?, bool) Pick(string gw, params string?[] hops) =>
            RouteProbe.PickIspHop(gw, (IReadOnlyList<string?>)hops);

        [Fact] public void First_public_is_isp() => Assert.Equal(("121.1.1.1", false), Pick("192.168.0.1", "121.1.1.1"));
        [Fact] public void Cgnat_is_isp() => Assert.Equal(("100.64.0.1", false), Pick("192.168.0.1", "100.64.0.1", "121.1.1.1"));
        [Fact] public void Private_before_isp_is_ambiguous() => Assert.Equal(("121.1.1.1", true), Pick("192.168.0.1", "10.0.0.1", "121.1.1.1"));
        [Fact] public void No_answer_is_none() => Assert.Equal(((string?)null, false), Pick("192.168.0.1", null, null));
        [Fact] public void Gateway_itself_is_skipped() => Assert.Equal(("121.1.1.1", false), Pick("192.168.0.1", "192.168.0.1", "121.1.1.1"));
        [Fact] public void Gateway_that_is_public_is_skipped() => Assert.Equal(("121.1.1.1", false), Pick("203.0.113.1", "203.0.113.1", "121.1.1.1"));
        [Fact] public void Link_local_and_loopback_are_skipped() => Assert.Equal(("121.1.1.1", false), Pick("192.168.0.1", "169.254.1.1", "127.0.0.1", "121.1.1.1"));
        [Fact] public void Destination_only_is_none() => Assert.Equal(((string?)null, false), Pick("192.168.0.1", null, "1.1.1.1"));
        [Fact] public void Ipv6_and_garbage_are_skipped() => Assert.Equal(("121.1.1.1", false), Pick("192.168.0.1", "fe80::1", "abc", "121.1.1.1"));
        [Fact] public void Private_172_range_edges() => Assert.Equal(("172.32.0.1", true), Pick("192.168.0.1", "172.31.255.1", "172.32.0.1"));
        [Fact] public void Private_only_keeps_ambiguous_flag() => Assert.Equal(((string?)null, true), Pick("192.168.0.1", "10.0.0.1", null));
        [Fact] public void Private_gateway_skip_does_not_make_ambiguous() => Assert.Equal(("121.1.1.1", false), Pick("10.0.0.1", "10.0.0.1", "121.1.1.1"));
    }
}
