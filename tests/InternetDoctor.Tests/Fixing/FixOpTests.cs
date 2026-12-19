using System;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class FixOpTests
    {
        const string Id = FakeSettings.Adapter;
        static readonly string[] None = new string[0];
        static readonly string[] CloudflareV4 = { "1.1.1.1", "1.0.0.1" }, CloudflareV6 = { "2606:4700:4700::1111", "2606:4700:4700::1001" };

        [Theory]
        [InlineData("dns|" + Id + "|cloudflare", true)]
        [InlineData("dns|" + Id + "|google", true)]
        [InlineData("dns|" + Id + "|kt", true)]
        [InlineData("dnsset|" + Id + "|dhcp|dhcp", true)]
        [InlineData("dnsset|" + Id + "|192.0.2.1,192.0.2.2|dhcp", true)]
        [InlineData("dnsset|" + Id + "|dhcp|2001:db8::1,fe80::1%12", true)]
        [InlineData("dnsset|" + Id + "|192.0.2.1,192.0.2.2,192.0.2.3,192.0.2.4|2001:db8::1", true)]
        [InlineData("autotuning|disabled", true)]
        [InlineData("autotuning|highlyrestricted", true)]
        [InlineData("autotuning|restricted", true)]
        [InlineData("autotuning|normal", true)]
        [InlineData("sharing|0", true)]
        [InlineData("sharing|1", true)]
        [InlineData("sharing|2", true)]
        [InlineData("sharing|3", true)]
        [InlineData("proxy|0", false)]
        [InlineData("proxy|1", false)]
        public void Every_op_round_trips_through_Encode_and_TryParse(string text, bool needsAdmin)
        {
            var op = FixOp.TryParse(text);
            Assert.NotNull(op);
            Assert.Equal(text, op!.Encode());
            Assert.Equal(needsAdmin, op.NeedsAdmin);
        }

        [Fact]
        public void Encode_writes_the_documented_text()
        {
            Assert.Equal("dns|" + Id + "|cloudflare", new SetDnsCandidate(Id, "cloudflare").Encode());
            Assert.Equal("dnsset|" + Id + "|dhcp|2001:db8::1,2001:db8::2", new RestoreDns(Id, null, new[] { "2001:db8::1", "2001:db8::2" }).Encode());
            Assert.Equal("autotuning|normal", new SetAutoTuning("normal").Encode());
            Assert.Equal("sharing|0", new SetUpdateSharing(0).Encode());
            Assert.Equal("proxy|0", new SetProxyEnabled(false).Encode());
        }

        [Theory]
        [InlineData("")]
        [InlineData("rm|x")]
        [InlineData("dns|not-a-guid|cloudflare")]
        [InlineData("dns|" + Id + "|evil")]
        [InlineData("dns|" + Id + "|Cloudflare")]
        [InlineData("dns|" + Id)]
        [InlineData("dns|" + Id + "|cloudflare|x")]
        [InlineData("dns|00000000-0000-0000-0000-0000000000AA|cloudflare")]
        [InlineData("DNS|" + Id + "|cloudflare")]
        [InlineData(" dns|" + Id + "|cloudflare")]
        [InlineData("dnsset|" + Id + "|1.1.1.1 & calc|dhcp")]
        [InlineData("dnsset|" + Id + "|dhcp|fe80::1%12 & calc")]
        [InlineData("dnsset|" + Id + "|2001:db8::1|dhcp")]   // IPv4 자리에 IPv6
        [InlineData("dnsset|" + Id + "|dhcp|192.0.2.1")]     // IPv6 자리에 IPv4
        [InlineData("dnsset|" + Id + "||dhcp")]
        [InlineData("dnsset|" + Id + "|dhcp|")]
        [InlineData("dnsset|" + Id + "|192.0.2.1,|dhcp")]
        [InlineData("dnsset|" + Id + "|192.0.2.1,dhcp|dhcp")]
        [InlineData("dnsset|" + Id + "|192.0.2.1,192.0.2.2,192.0.2.3,192.0.2.4,192.0.2.5|dhcp")]
        [InlineData("dnsset|" + Id + "|dhcp")]
        [InlineData("dnsset|" + Id + "|dhcp|dhcp|dhcp")]
        [InlineData("autotuning|foo")]
        [InlineData("autotuning|experimental")]
        [InlineData("autotuning|normal|x")]
        [InlineData("sharing|9")]
        [InlineData("sharing|-1")]
        [InlineData("sharing|00")]
        [InlineData("sharing| 0")]
        [InlineData("sharing|0|0")]
        [InlineData("proxy|2")]
        [InlineData("proxy|0|x")]
        [InlineData("proxy")]
        public void TryParse_rejects(string text) => Assert.Null(FixOp.TryParse(text));

        [Fact]
        public void TryParse_rejects_oversized_text()
        {
            // 앞의 0은 값을 바꾸지 않으므로, 짧은 쪽은 통과하고 긴 쪽은 길이 때문에 거절된다
            string WithZone(int zeros) => "dnsset|" + Id + "|dhcp|fe80::1%" + new string('0', zeros) + "1";
            Assert.Equal("dnsset|" + Id + "|dhcp|fe80::1%1", FixOp.TryParse(WithZone(3))?.Encode());
            Assert.Null(FixOp.TryParse(WithZone(600)));
            Assert.Null(FixOp.TryParse(null!));
        }

        [Fact]
        public void Parsed_values_are_written_again_in_canonical_form() =>
            Assert.Equal("dnsset|" + Id + "|192.0.2.1|2001:db8::1",
                FixOp.TryParse("dnsset|" + Id.ToLowerInvariant() + "|192.0.2.1|2001:0DB8:0:0::0001")!.Encode());

        static DnsConfig Config(string[] v4, string[] v6, bool v4Manual, bool v6Manual) => new DnsConfig(v4, v6, v4Manual, v6Manual, false);

        [Theory]
        [InlineData(false, false, "dhcp|dhcp")]
        [InlineData(true, false, "192.0.2.1,192.0.2.2|dhcp")]
        [InlineData(false, true, "dhcp|fe80::1%12")]
        [InlineData(true, true, "192.0.2.1,192.0.2.2|fe80::1%12")]
        public void Capture_keeps_manual_addresses_and_marks_automatic_ones(bool v4Manual, bool v6Manual, string expected) =>
            Assert.Equal("dnsset|" + Id + "|" + expected,
                RestoreDns.Capture(Id, Config(new[] { "192.0.2.1", "192.0.2.2" }, new[] { "fe80::1%12" }, v4Manual, v6Manual)).Encode());

        [Fact]
        public void Capture_refuses_a_state_it_could_not_restore()
        {
            var five = Enumerable.Range(1, 5).Select(i => "192.0.2." + i).ToArray();
            Assert.Throws<InvalidOperationException>(() => RestoreDns.Capture(Id, Config(five, None, true, false)));
            Assert.Throws<InvalidOperationException>(() => RestoreDns.Capture(Id, Config(None, None, true, false)));
            Assert.Throws<InvalidOperationException>(() => RestoreDns.Capture(Id, Config(new[] { "x" }, None, true, false)));
        }

        [Fact]
        public void Expected_changes_ipv6_only_when_the_adapter_uses_it()
        {
            var op = new SetDnsCandidate(Id, "cloudflare");
            string[] v4 = { "192.0.2.1" }, v6 = { "2001:db8::1" };
            string Text(DnsConfig before) => RestoreDns.Expected(op, before, true).Encode();
            string both = new RestoreDns(Id, CloudflareV4, CloudflareV6).Encode(), v4Only = new RestoreDns(Id, CloudflareV4, null).Encode();

            Assert.Equal(v4Only, Text(Config(v4, None, false, false)));
            Assert.Equal(v4Only, Text(Config(v4, None, true, false)));
            Assert.Equal(both, Text(Config(v4, v6, false, false)));
            Assert.Equal(both, Text(Config(v4, v6, true, true)));
            Assert.Equal(both, Text(Config(None, v6, false, true)));
        }

        [Fact]
        public void Expected_leaves_ipv6_alone_when_the_candidate_has_none()
        {
            var op = new SetDnsCandidate(Id, "kt");
            Assert.Equal("dnsset|" + Id + "|168.126.63.1,168.126.63.2|2001:db8::1",
                RestoreDns.Expected(op, Config(None, new[] { "2001:db8::1" }, false, true), true).Encode());
            Assert.Equal("dnsset|" + Id + "|168.126.63.1,168.126.63.2|dhcp",
                RestoreDns.Expected(op, Config(None, new[] { "2001:db8::1" }, false, false), true).Encode());
        }

        [Fact]
        public void Expected_leaves_ipv6_alone_when_the_adapter_cannot_use_it()
        {
            var op = new SetDnsCandidate(Id, "cloudflare");
            string[] v6 = { "2001:db8::1" };
            Assert.Equal(new RestoreDns(Id, CloudflareV4, v6).Encode(), RestoreDns.Expected(op, Config(None, v6, false, true), false).Encode());
            Assert.Equal(new RestoreDns(Id, CloudflareV4, null).Encode(), RestoreDns.Expected(op, Config(None, v6, false, false), false).Encode());

            var s = new FakeSettings { Ipv6Enabled = false };
            s.Dns[Id] = Config(CloudflareV4, v6, true, false);
            Assert.True(op.IsCurrent(s));
            s.Ipv6Enabled = true;
            Assert.False(op.IsCurrent(s));
        }

        [Fact]
        public void Current_describes_the_value_an_op_would_change()
        {
            var s = new FakeSettings { AutoTuning = "restricted", SharingMode = 3, ProxyEnabled = true };
            s.Dns[Id] = Config(new[] { "192.0.2.1" }, None, true, false);
            string now = "dnsset|" + Id + "|192.0.2.1|dhcp";
            Assert.Equal(now, new SetDnsCandidate(Id, "google").Current(s).Encode());
            Assert.Equal(now, new RestoreDns(Id, null, null).Current(s).Encode());
            Assert.Equal("autotuning|restricted", new SetAutoTuning("normal").Current(s).Encode());
            Assert.Equal("sharing|3", new SetUpdateSharing(0).Current(s).Encode());
            Assert.Equal("proxy|1", new SetProxyEnabled(false).Current(s).Encode());
            Assert.Empty(s.Applied);
        }

        [Fact]
        public void Current_refuses_a_value_that_could_not_be_restored_later()
        {
            var s = new FakeSettings { AutoTuning = "experimental", SharingMode = 99 };
            Assert.Throws<InvalidOperationException>(() => new SetAutoTuning("normal").Current(s));
            Assert.Throws<InvalidOperationException>(() => new SetUpdateSharing(0).Current(s));
            s.SharingMode = null;
            Assert.Throws<InvalidOperationException>(() => new SetUpdateSharing(0).Current(s));
            s.Unreadable = true;
            Assert.Throws<InvalidOperationException>(() => new SetProxyEnabled(false).Current(s));
        }

        [Fact]
        public void State_compares_the_manual_flag_and_the_addresses_in_order()
        {
            var auto = new RestoreDns(Id, null, null);
            Assert.True(auto.IsStateOf(Config(new[] { "192.0.2.1" }, None, false, false)));
            Assert.True(auto.IsStateOf(Config(new[] { "192.0.2.99" }, new[] { "2001:db8::9" }, false, false)));
            Assert.False(auto.IsStateOf(Config(new[] { "192.0.2.1" }, None, true, false)));

            var manual = new RestoreDns(Id, new[] { "192.0.2.1", "192.0.2.2" }, new[] { "fe80::1%12" });
            bool Same(string[] v4, string v6, bool manualV4 = true) => manual.IsStateOf(Config(v4, new[] { v6 }, manualV4, true));
            Assert.True(Same(new[] { "192.0.2.1", "192.0.2.2" }, "FE80:0::1%12"));
            Assert.False(Same(new[] { "192.0.2.2", "192.0.2.1" }, "fe80::1%12"));
            Assert.False(Same(new[] { "192.0.2.1" }, "fe80::1%12"));
            Assert.False(Same(new[] { "192.0.2.1", "192.0.2.2" }, "fe80::1%13"));
            Assert.False(Same(new[] { "192.0.2.1", "192.0.2.2" }, "fe80::1%12", manualV4: false));
        }
    }
}
