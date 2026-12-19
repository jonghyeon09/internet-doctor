using System;
using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>명령은 글자로만 확인하고 실행하지 않는다.</summary>
    public class DnsChangeTests
    {
        const string Id = FakeSettings.Adapter;
        static readonly string[] None = new string[0];
        static readonly DnsConfig Both = new DnsConfig(new[] { "192.0.2.1", "192.0.2.2" }, new[] { "2001:db8::1" }, true, false, false);
        static readonly DnsConfig V4Only = new DnsConfig(new[] { "192.0.2.1" }, None, false, false, false);

        const string SetV4 = "interface ipv4 set dnsservers name=12 source=static address=1.1.1.1 register=primary validate=no";
        const string AddV4 = "interface ipv4 add dnsservers name=12 address=1.0.0.1 index=2 validate=no";
        const string SetV6 = "interface ipv6 set dnsservers name=12 source=static address=2606:4700:4700::1111 register=primary validate=no";
        const string AddV6 = "interface ipv6 add dnsservers name=12 address=2606:4700:4700::1001 index=2 validate=no";
        const string BackV4 = "interface ipv4 set dnsservers name=12 source=static address=192.0.2.1 register=primary validate=no";
        const string BackV4Second = "interface ipv4 add dnsservers name=12 address=192.0.2.2 index=2 validate=no";
        const string BackV6 = "interface ipv6 set dnsservers name=12 source=dhcp";

        static RestoreDns Cloudflare(DnsConfig before) => RestoreDns.Expected(new SetDnsCandidate(Id, "cloudflare"), before);

        static DnsConfig StateOf(RestoreDns d) => new DnsConfig(d.V4 ?? None, d.V6 ?? None, d.V4 != null, d.V6 != null, false);

        [Fact]
        public void Netsh_argument_lists()
        {
            Assert.Equal(new[] { "interface ipv4 set dnsservers name=7 source=dhcp" }, DnsChange.Arguments("ipv4", 7, null));
            Assert.Equal(new[]
            {
                "interface ipv6 set dnsservers name=7 source=static address=fe80::1%12 register=primary validate=no",
                "interface ipv6 add dnsservers name=7 address=2001:db8::2 index=2 validate=no",
                "interface ipv6 add dnsservers name=7 address=2001:db8::3 index=3 validate=no",
            }, DnsChange.Arguments("ipv6", 7, new[] { "fe80::1%12", "2001:db8::2", "2001:db8::3" }));
        }

        /// <summary>처음 읽으면 before, 그 뒤로는 after다. failAt번째 명령(1부터)은 실패한다.</summary>
        static (List<string> Commands, Exception? Error) Run(DnsConfig before, DnsConfig after, params int[] failAt)
        {
            var ran = new List<string>();
            int reads = 0;
            var error = Record.Exception(() => DnsChange.Run(12, Cloudflare, () => reads++ == 0 ? before : after, args =>
            {
                ran.Add(args);
                if (failAt.Contains(ran.Count)) throw new InvalidOperationException("step " + ran.Count);
            }));
            return (ran, error);
        }

        [Fact]
        public void Changes_both_families_when_ipv6_is_used()
        {
            var (ran, error) = Run(Both, StateOf(Cloudflare(Both)));
            Assert.Null(error);
            Assert.Equal(new[] { SetV4, AddV4, SetV6, AddV6 }, ran);
        }

        [Fact]
        public void A_family_that_stays_the_same_gets_no_command()
        {
            var (ran, error) = Run(V4Only, StateOf(Cloudflare(V4Only)));
            Assert.Null(error);
            Assert.Equal(new[] { SetV4, AddV4 }, ran);
        }

        [Theory]
        [InlineData(1, new[] { SetV4, BackV4, BackV4Second })]
        [InlineData(2, new[] { SetV4, AddV4, BackV4, BackV4Second })]
        [InlineData(4, new[] { SetV4, AddV4, SetV6, AddV6, BackV4, BackV4Second, BackV6 })]
        public void Failure_halfway_puts_the_touched_families_back(int failAt, string[] expected)
        {
            var (ran, error) = Run(Both, Both, failAt);
            Assert.Equal(expected, ran);
            Assert.Equal("step " + failAt, error!.Message);
        }

        [Fact]
        public void Failed_restore_still_tries_the_other_family_and_reports_the_first_error()
        {
            var (ran, error) = Run(Both, Both, 3, 4);
            Assert.Equal(new[] { SetV4, AddV4, SetV6, BackV4, BackV6 }, ran);
            Assert.Equal("step 3", error!.Message);
        }

        [Fact]
        public void A_value_that_did_not_take_is_an_error_and_is_put_back()
        {
            var (ran, error) = Run(V4Only, V4Only);
            Assert.IsType<InvalidOperationException>(error);
            Assert.Equal(new[] { SetV4, AddV4, "interface ipv4 set dnsservers name=12 source=dhcp" }, ran);
        }

        [Fact]
        public void Nothing_runs_when_the_current_state_is_unreadable_or_could_not_be_put_back()
        {
            var tooMany = V4Only with { V4 = Enumerable.Range(1, 5).Select(i => "192.0.2." + i).ToArray(), V4Manual = true };
            var (ran, error) = Run(tooMany, tooMany);
            Assert.IsType<InvalidOperationException>(error);
            Assert.Empty(ran);

            Assert.Throws<TimeoutException>(() => DnsChange.Run(12, Cloudflare, () => throw new TimeoutException(), ran.Add));
            Assert.Empty(ran);
        }
    }
}
