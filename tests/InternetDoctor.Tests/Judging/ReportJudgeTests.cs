using System;
using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Judging
{
    public class ReportJudgeTests
    {
        static readonly DateTime T1 = new DateTime(2026, 12, 19, 10, 0, 0), T2 = T1.AddMinutes(1);
        static PingStats Ping(double ms) => new PingStats(Thresholds.PingCount, Thresholds.PingCount, ms);
        static Measurements SlowGateway(Measurements m, double ms = 30) => m with { Path = m.Path with { Gateway = Ping(ms), IspHop = Ping(ms + 20), Anchor = Ping(ms + 25) } };
        static Measurements Restricted(Measurements m) =>
            m with { Pc = m.Pc with { AutoTuning = new AutoTuningInfo("restricted", false) } };
        /// <summary>첫 DNS 서버가 죽었다. names는 그래도 윈도우를 통해 이름이 풀리는지다.</summary>
        static Measurements DeadDns(Measurements m, bool? names = false) =>
            m with { NamesResolve = names, Dns = new DnsMeasure(new DnsServerResult("current", 10, 0, null), new List<DnsServerResult> { new DnsServerResult("google", 10, 10, 12) }) };
        static Measurements DeadProxy(bool? web) => Fakes.HealthyWired() with { WebWorks = web, Pc = Fakes.HealthyWired().Pc with { Proxy = new ProxyInfo(true, "x", false, false) } };

        static Report B(Measurements m, DateTime? at = null) => ReportJudge.Build(m, at ?? T1);

        [Fact] public void Build_records_download_when_measured_else_empty()
        {
            Assert.Equal(new double?[] { 200 }, B(Fakes.HealthyWired()).Downloads);
            Assert.Empty(B(Fakes.HealthyWired() with { DownloadMbps = null }).Downloads);
        }

        [Fact] public void Build_slow_segment_without_problem_is_Problems()
        {
            var r = B(SlowGateway(Fakes.HealthyWired()));
            Assert.Equal(Overall.Problems, r.Overall);
        }

        [Fact] public void Broken_segment_is_Offline()
        {
            var m = Fakes.HealthyWired();
            var r = B(m with { Path = m.Path with { Online = false, Gateway = new PingStats(50, 0, null) } });
            Assert.Equal(Overall.Offline, r.Overall);
        }

        [Fact] public void Unknown_only_is_Healthy()
        {
            var m = Fakes.HealthyWired() with { DownloadMbps = null, Sites = new List<SiteMeasure>() };
            Assert.Equal(Overall.Healthy, B(m).Overall);
        }

        [Fact] public void BlockedByPcSettings_true_for_dead_dns_and_dead_proxy_false_for_slow_dns()
        {
            Assert.True(ReportJudge.BlockedByPcSettings(B(DeadDns(Fakes.HealthyWired()))));
            Assert.True(ReportJudge.BlockedByPcSettings(B(DeadProxy(false))));
            var slow = Fakes.HealthyWired() with
            {
                Dns = new DnsMeasure(new DnsServerResult("current", 10, 10, 90), new List<DnsServerResult> { new DnsServerResult("google", 10, 10, 12) }),
            };
            Assert.False(ReportJudge.BlockedByPcSettings(B(slow)));
            Assert.False(ReportJudge.BlockedByPcSettings(B(Fakes.HealthyWired())));
        }

        /// <summary>윈도우는 두 번째 DNS 서버로 넘어가고, 죽은 프록시는 일부 접속에만 쓰일 수 있다. 정말 안 되는 것을 확인했을 때만 인터넷이 안 된다고 한다.</summary>
        [Theory, InlineData(true), InlineData(null)]
        public void Dead_server_is_only_a_problem_unless_the_internet_really_fails(bool? works)
        {
            foreach (var m in new[] { DeadDns(Fakes.HealthyWired(), works), DeadProxy(works) })
            {
                var r = B(m);
                Assert.Equal((Overall.Problems, false), (r.Overall, ReportJudge.BlockedByPcSettings(r)));
                Assert.True(Assert.Single(r.Problems).CanFix);
                Assert.DoesNotContain(SegmentStatus.Broken, r.Segments.Values);
                Assert.Equal(Overall.Problems, ReportJudge.Confirm(r, B(m, T2), false).Overall);
            }
        }

        /// <summary>회선이 끊겼으면 이름이나 웹이 안 되는 것은 PC 설정의 증거가 아니다.</summary>
        [Fact] public void A_broken_line_is_not_blamed_on_pc_settings()
        {
            foreach (var m in new[] { DeadDns(Fakes.HealthyWired()), DeadProxy(false) })
            {
                var r = B(m with { Path = m.Path with { Online = false } });
                Assert.Equal((Overall.Offline, false), (r.Overall, ReportJudge.BlockedByPcSettings(r)));
            }
        }

        [Theory]
        [InlineData(false, false, Overall.Offline)]
        [InlineData(true, false, Overall.Problems)]
        [InlineData(null, false, Overall.Problems)]
        [InlineData(false, true, Overall.Problems)]
        public void The_internet_fails_only_if_it_failed_both_times(bool? first, bool? second, object overall)
        {
            Assert.Equal(overall, ReportJudge.Confirm(B(DeadDns(Fakes.HealthyWired(), first)), B(DeadDns(Fakes.HealthyWired(), second), T2), false).Overall);
            Assert.Equal(overall, ReportJudge.Confirm(B(DeadProxy(first)), B(DeadProxy(second), T2), false).Overall);
        }

        [Fact] public void Dead_dns_without_usable_candidate_is_not_Offline()
        {
            var m = DeadDns(Fakes.HealthyWired());
            m = m with { Dns = new DnsMeasure(m.Dns.Current, new List<DnsServerResult>()) };
            Assert.Equal(Overall.Healthy, B(m).Overall);
        }

        // ---- Confirm ----
        [Fact] public void Confirm_drops_problem_seen_once()
        {
            var a = B(Restricted(Fakes.HealthyWired()));
            var b = B(Fakes.HealthyWired(), T2);
            var r = ReportJudge.Confirm(a, b, true);
            Assert.Empty(r.Problems);
            Assert.Equal(Overall.Healthy, r.Overall);
            r = ReportJudge.Confirm(b, a, true);
            Assert.Empty(r.Problems);
        }

        [Fact] public void Confirm_keeps_slow_only_if_seen_twice()
        {
            var slow = B(SlowGateway(Fakes.HealthyWired()));
            var ok = B(Fakes.HealthyWired(), T2);
            var twice = ReportJudge.Confirm(slow, B(SlowGateway(Fakes.HealthyWired()), T2), true);
            Assert.Equal(SegmentStatus.Slow, twice.Segments[Segment.PcRouter]);
            Assert.Contains(twice.Problems, p => p.Id == ProblemId.SlowSegment);
            Assert.Equal(Overall.Problems, twice.Overall);

            var firstOnly = ReportJudge.Confirm(slow, ok, true);
            Assert.Equal(SegmentStatus.Normal, firstOnly.Segments[Segment.PcRouter]);

            var secondOnly = ReportJudge.Confirm(ok, B(SlowGateway(Fakes.HealthyWired()), T2), true);
            Assert.Equal(SegmentStatus.Normal, secondOnly.Segments[Segment.PcRouter]);
            Assert.DoesNotContain(secondOnly.Problems, p => p.Id == ProblemId.SlowSegment);
            Assert.Equal(Overall.Healthy, secondOnly.Overall);
        }

        [Fact] public void Confirm_drops_slow_segment_problem_when_segment_downgraded_but_keeps_others()
        {
            var a = B(Restricted(SlowGateway(Fakes.HealthyWired())));
            var b = B(Restricted(Fakes.HealthyWired()), T2);
            var r = ReportJudge.Confirm(a, b, true);
            Assert.Equal(new[] { ProblemId.AutoTuning }, r.Problems.Select(p => p.Id).ToArray());
        }

        [Fact] public void Confirm_uses_second_data_time_and_second_problem_values()
        {
            var first = Restricted(Fakes.HealthyWired());
            var second = Restricted(Fakes.HealthyWired()) with { DownloadMbps = 77 };
            var r = ReportJudge.Confirm(B(first), B(second, T2), true);
            Assert.Same(second, r.Data);
            Assert.Equal(T2, r.TakenAt);
        }

        [Fact] public void Confirm_keeps_slow_site_only_when_both_name_it()
        {
            Measurements One(string host) => Fakes.HealthyWired() with
            {
                Sites = new List<SiteMeasure>
                {
                    new SiteMeasure(host, 500), new SiteMeasure("b.example", 20), new SiteMeasure("c.example", 20), new SiteMeasure("d.example", 20),
                },
            };
            Assert.Equal("a.example", ReportJudge.Confirm(B(One("a.example")), B(One("a.example"), T2), true).SlowSite);
            Assert.Null(ReportJudge.Confirm(B(One("a.example")), B(One("x.example"), T2), true).SlowSite);
            Assert.Null(ReportJudge.Confirm(B(Fakes.HealthyWired()), B(One("a.example"), T2), true).SlowSite);
        }

        [Fact] public void Confirm_broken_in_second_stays_broken()
        {
            var m = Fakes.HealthyWired();
            var broken = B(m with { Path = m.Path with { Online = false, Gateway = new PingStats(50, 0, null) } }, T2);
            var r = ReportJudge.Confirm(B(m), broken, true);
            Assert.Equal(SegmentStatus.Broken, r.Segments[Segment.PcRouter]);
            Assert.Equal(Overall.Offline, r.Overall);
        }

        [Fact] public void Confirm_downloads_concatenate_only_when_remeasured()
        {
            var a = B(Fakes.HealthyWired());
            var b = B(Fakes.HealthyWired() with { DownloadMbps = 150 }, T2);
            Assert.Equal(new double?[] { 200, 150 }, ReportJudge.Confirm(a, b, true).Downloads);
            Assert.Equal(new double?[] { 200 }, ReportJudge.Confirm(a, b, false).Downloads);
        }

        [Fact] public void Confirm_dead_dns_stays_Offline_and_dns_seen_once_is_dropped()
        {
            var dead = B(DeadDns(Fakes.HealthyWired()));
            Assert.Equal(Overall.Offline, ReportJudge.Confirm(dead, B(DeadDns(Fakes.HealthyWired()), T2), true).Overall);
            var once = ReportJudge.Confirm(dead, B(Fakes.HealthyWired(), T2), true);
            Assert.Empty(once.Problems);
            Assert.Equal(Overall.Healthy, once.Overall);
        }

        // ---- round 1 review ----
        static Measurements GatewayDead(Measurements m, bool online) =>
            m with { Path = m.Path with { Online = online, Gateway = new PingStats(50, 0, null) } };

        [Fact] public void Confirm_second_only_slow_depends_on_first_status()
        {
            var m = Fakes.HealthyWired();
            var slow = B(SlowGateway(m), T2);
            // first Unknown: gateway silent but online -> PcRouter Unknown
            var unknownFirst = B(GatewayDead(m, true));
            Assert.Equal(SegmentStatus.Unknown, unknownFirst.Segments[Segment.PcRouter]);
            Assert.Equal(SegmentStatus.Unknown, ReportJudge.Confirm(unknownFirst, slow, true).Segments[Segment.PcRouter]);
            // first Broken
            var brokenFirst = B(GatewayDead(m, false));
            Assert.Equal(SegmentStatus.Broken, brokenFirst.Segments[Segment.PcRouter]);
            Assert.Equal(SegmentStatus.Unknown, ReportJudge.Confirm(brokenFirst, slow, true).Segments[Segment.PcRouter]);
            // first Normal
            Assert.Equal(SegmentStatus.Normal, ReportJudge.Confirm(B(m), slow, true).Segments[Segment.PcRouter]);
        }

        [Fact] public void Confirm_with_remeasured_true_and_null_second_download_adds_nothing()
        {
            var a = B(Fakes.HealthyWired());
            var b = B(Fakes.HealthyWired() with { DownloadMbps = null }, T2);
            Assert.Equal(new double?[] { 200 }, ReportJudge.Confirm(a, b, true).Downloads);
        }
    }
}
