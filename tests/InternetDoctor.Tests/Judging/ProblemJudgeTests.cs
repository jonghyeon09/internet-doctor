using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Judging
{
    public class ProblemJudgeTests
    {
        static IReadOnlyList<Problem> Run(Measurements m) => ReportJudge.Build(m, System.DateTime.Now).Problems;
        static Problem? Find(Measurements m, ProblemId id) => Run(m).FirstOrDefault(p => p.Id == id);
        static bool Has(Measurements m, ProblemId id) => Find(m, id) != null;

        static PingStats Ping(double ms) => new PingStats(Thresholds.PingCount, Thresholds.PingCount, ms);
        static Measurements Pc(Measurements m, System.Func<PcState, PcState> f) => m with { Pc = f(m.Pc) };
        static Measurements Adapter(Measurements m, System.Func<AdapterInfo, AdapterInfo> f) => Pc(m, p => p with { Adapter = f(p.Adapter!) });
        static Measurements Dns(Measurements m, DnsServerResult cur, params DnsServerResult[] cands) =>
            m with { Dns = new DnsMeasure(cur, cands.ToList()) };
        static DnsServerResult R(string key, int asked, int answered, double? ms) => new DnsServerResult(key, asked, answered, ms);
        static Measurements SetDnsCfg(Measurements m, System.Func<DnsConfig, DnsConfig> f) =>
            Adapter(m, a => a with { Dns = f(a.Dns) });

        // ---- DNS ----
        [Fact] public void Dns_80ms_vs_candidate_45ms_is_not_a_problem() =>
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 10, 80), R("google", 10, 10, 45)), ProblemId.Dns));

        [Fact] public void Dns_55ms_vs_candidate_20ms_picks_fastest()
        {
            var m = Dns(Fakes.HealthyWired(), R("current", 10, 10, 55),
                R("google", 10, 10, 30), R("cloudflare", 10, 10, 20), R("kt", 10, 10, 25));
            var p = Find(m, ProblemId.Dns)!;
            Assert.Equal("cloudflare", p.Detail);
            Assert.True(p.CanFix);
            Assert.True(p.CheckedByDefault);
        }

        [Fact] public void Dns_boundary_50_no_51_yes()
        {
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 10, 50), R("cloudflare", 10, 10, 12)), ProblemId.Dns));
            Assert.True(Has(Dns(Fakes.HealthyWired(), R("current", 10, 10, 51), R("cloudflare", 10, 10, 12)), ProblemId.Dns));
        }

        [Fact] public void Dns_gain_under_30ms_is_not_a_problem() =>
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 10, 55), R("cloudflare", 10, 10, 26)), ProblemId.Dns));

        [Fact] public void Dns_dead_boundary_half_answered_is_dead_more_than_half_is_not()
        {
            Assert.True(Has(Dns(Fakes.HealthyWired(), R("current", 10, 5, 10), R("cloudflare", 10, 10, 12)), ProblemId.Dns));
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 6, 10), R("cloudflare", 10, 10, 12)), ProblemId.Dns));
        }

        [Fact] public void Dns_candidate_answering_half_or_less_is_not_used() =>
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 0, null), R("cloudflare", 10, 5, 12)), ProblemId.Dns));

        [Fact] public void Dns_candidate_without_median_is_not_used() =>
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 10, 0, null), R("cloudflare", 10, 10, null)), ProblemId.Dns));

        [Fact] public void Dns_nothing_asked_is_no_problem() =>
            Assert.False(Has(Dns(Fakes.HealthyWired(), R("current", 0, 0, null), R("cloudflare", 10, 10, 12)), ProblemId.Dns));

        [Fact] public void Dns_manual_slow_is_guide_only()
        {
            var m = SetDnsCfg(Dns(Fakes.HealthyWired(), R("current", 10, 10, 90), R("cloudflare", 10, 10, 12)),
                d => d with { V4Manual = true });
            var p = Find(m, ProblemId.Dns)!;
            Assert.False(p.CanFix);
            Assert.False(p.CheckedByDefault);
        }

        [Fact] public void Dns_manual_dead_is_fixable_unchecked()
        {
            var m = SetDnsCfg(Dns(Fakes.HealthyWired(), R("current", 10, 0, null), R("cloudflare", 10, 10, 12)),
                d => d with { V4Manual = true });
            var p = Find(m, ProblemId.Dns)!;
            Assert.True(p.CanFix);
            Assert.False(p.CheckedByDefault);
            Assert.Equal(Overall.Offline, ReportJudge.Build(m with { NamesResolve = false }, System.DateTime.Now).Overall);
        }

        [Fact] public void Dns_on_laptop_is_unchecked()
        {
            var m = Pc(Dns(Fakes.HealthyWired(), R("current", 10, 10, 90), R("cloudflare", 10, 10, 12)), p => p with { IsLaptop = true });
            var p2 = Find(m, ProblemId.Dns)!;
            Assert.True(p2.CanFix);
            Assert.False(p2.CheckedByDefault);
        }

        /// <summary>되돌려 줄 수 없으므로 죽었어도 안내만 한다.</summary>
        [Fact] public void Dns_set_per_network_profile_is_guide_only_even_when_dead()
        {
            foreach (var m in new[] { SlowDnsM(Fakes.HealthyWired()), DeadDnsM(Fakes.HealthyWired()) })
            {
                var p = Find(SetDnsCfg(m, d => d with { V4Manual = true, PerProfile = true }), ProblemId.Dns)!;
                Assert.Equal((false, false), (p.CanFix, p.CheckedByDefault));
            }
        }

        [Fact] public void Dns_with_vpn_or_encrypted_is_guide_only()
        {
            var slow = Dns(Fakes.HealthyWired(), R("current", 10, 10, 90), R("cloudflare", 10, 10, 12));
            Assert.False(Find(Pc(slow, p => p with { VpnActive = true }), ProblemId.Dns)!.CanFix);
            Assert.False(Find(SetDnsCfg(slow, d => d with { Encrypted = true }), ProblemId.Dns)!.CanFix);
        }

        // ---- Proxy ----
        [Fact] public void Proxy_dead_is_offline_with_fix()
        {
            var m = Pc(Fakes.HealthyWired(), p => p with { Proxy = new ProxyInfo(true, "x:8080", false, false) });
            var p2 = Find(m, ProblemId.Proxy)!;
            Assert.True(p2.CanFix);
            Assert.True(p2.CheckedByDefault);
            Assert.Equal(Overall.Offline, ReportJudge.Build(m with { WebWorks = false }, System.DateTime.Now).Overall);
        }

        [Fact] public void Dead_proxy_by_policy_is_guide_only()
        {
            var m = Pc(Fakes.HealthyWired(), p => p with { Proxy = new ProxyInfo(true, "x:8080", false, true) });
            Assert.False(Find(m, ProblemId.Proxy)!.CanFix);
        }

        [Fact] public void Proxy_reachable_but_slow_is_not_fixable() =>
            Assert.False(Has(Pc(Fakes.HealthyWired(), p => p with { Proxy = new ProxyInfo(true, "x:8080", true, false) }), ProblemId.Proxy));

        [Fact] public void Proxy_unknown_reachability_is_no_problem() =>
            Assert.False(Has(Pc(Fakes.HealthyWired(), p => p with { Proxy = new ProxyInfo(true, "x:8080", null, false) }), ProblemId.Proxy));

        [Fact] public void Proxy_disabled_is_no_problem() =>
            Assert.False(Has(Pc(Fakes.HealthyWired(), p => p with { Proxy = new ProxyInfo(false, "x:8080", false, false) }), ProblemId.Proxy));

        // ---- AutoTuning ----
        [Fact] public void AutoTuning_restricted_yes_normal_no()
        {
            Assert.True(Has(Pc(Fakes.HealthyWired(), p => p with { AutoTuning = new AutoTuningInfo("restricted", false) }), ProblemId.AutoTuning));
            Assert.False(Has(Pc(Fakes.HealthyWired(), p => p with { AutoTuning = new AutoTuningInfo("normal", false) }), ProblemId.AutoTuning));
        }

        [Fact] public void AutoTuning_by_policy_is_guide_only() =>
            Assert.False(Find(Pc(Fakes.HealthyWired(), p => p with { AutoTuning = new AutoTuningInfo("disabled", true) }), ProblemId.AutoTuning)!.CanFix);

        // ---- UpdateSharing ----
        static Measurements Sharing(double? up, int? mode, bool policy = false) =>
            Pc(Fakes.HealthyWired(), p => p with { Sharing = new UpdateSharing(up, mode, policy) });

        [Fact] public void Sharing_upload_1_no_1_1_yes()
        {
            Assert.False(Has(Sharing(1.0, 1), ProblemId.UpdateSharing));
            Assert.True(Has(Sharing(1.1, 1), ProblemId.UpdateSharing));
        }
        [Fact] public void Sharing_enabled_without_upload_is_no_problem() => Assert.False(Has(Sharing(0, 1), ProblemId.UpdateSharing));
        [Fact] public void Sharing_upload_unknown_is_no_problem() => Assert.False(Has(Sharing(null, 1), ProblemId.UpdateSharing));
        [Fact] public void Sharing_mode_2_fixable_mode_99_guide_only()
        {
            Assert.True(Find(Sharing(5, 2), ProblemId.UpdateSharing)!.CanFix);
            Assert.False(Find(Sharing(5, 99), ProblemId.UpdateSharing)!.CanFix);
            Assert.False(Find(Sharing(5, null), ProblemId.UpdateSharing)!.CanFix);
            Assert.False(Find(Sharing(5, 1, true), ProblemId.UpdateSharing)!.CanFix);
        }

        // ---- AppUsage ----
        [Fact] public void AppUsage_5_no_5_1_yes()
        {
            Assert.False(Has(Pc(Fakes.HealthyWired(), p => p with { UsageMbps = 5 }), ProblemId.AppUsage));
            Assert.True(Has(Pc(Fakes.HealthyWired(), p => p with { UsageMbps = 5.1 }), ProblemId.AppUsage));
        }

        // ---- Vpn ----
        static Measurements Vpn(double? download, params double?[] sites) =>
            Pc(Fakes.HealthyWired() with
            {
                DownloadMbps = download,
                Sites = sites.Select((v, i) => new SiteMeasure("s" + i, v)).ToList(),
            }, p => p with { VpnActive = true });

        [Fact] public void Vpn_with_fast_internet_is_no_problem() => Assert.False(Has(Vpn(200, 20, 20, 20, 20), ProblemId.Vpn));
        [Fact] public void Vpn_download_9_9_yes_10_no()
        {
            Assert.True(Has(Vpn(9.9, 20, 20, 20, 20), ProblemId.Vpn));
            Assert.False(Has(Vpn(10, 20, 20, 20, 20), ProblemId.Vpn));
        }
        [Fact] public void Vpn_two_slow_or_failed_sites_yes_one_no()
        {
            Assert.True(Has(Vpn(200, 301, null, 20, 20), ProblemId.Vpn));
            Assert.False(Has(Vpn(200, 301, 20, 20, 20), ProblemId.Vpn));
        }
        [Fact] public void Vpn_problem_is_guide_only_and_ignores_segment_status()
        {
            var p = Find(Vpn(5, 20, 20, 20, 20), ProblemId.Vpn)!;
            Assert.False(p.CanFix);
            Assert.False(p.CheckedByDefault);
        }
        [Fact] public void Slow_download_without_vpn_is_not_vpn_problem() =>
            Assert.False(Has(Fakes.HealthyWired() with { DownloadMbps = 5 }, ProblemId.Vpn));

        // ---- Wifi ----
        static Measurements WifiSig(int? signal, bool? is24, bool denied = false, double gwMs = 4) =>
            Fakes.HealthyWifi() with
            {
                Pc = Fakes.HealthyWifi().Pc with { Wifi = new WifiInfo(signal, is24, denied) },
                Path = Fakes.HealthyWifi().Path with { Gateway = Ping(gwMs), IspHop = Ping(gwMs + 30), Anchor = Ping(gwMs + 30) },
            };

        [Fact] public void Wifi_signal_49_yes_50_no()
        {
            Assert.True(Has(WifiSig(49, false), ProblemId.Wifi));
            Assert.False(Has(WifiSig(50, false), ProblemId.Wifi));
        }
        [Fact] public void Wifi_24ghz_only_a_problem_when_router_segment_slow()
        {
            Assert.False(Has(WifiSig(90, true, gwMs: 20), ProblemId.Wifi));
            Assert.True(Has(WifiSig(90, true, gwMs: 21), ProblemId.Wifi));
        }
        [Fact] public void Wifi_access_denied_is_no_problem() => Assert.False(Has(WifiSig(null, null, true), ProblemId.Wifi));

        // ---- Cable ----
        [Fact] public void Cable_100_yes_101_no()
        {
            Assert.True(Has(Adapter(Fakes.HealthyWired(), a => a with { LinkMbps = 100 }), ProblemId.Cable));
            Assert.False(Has(Adapter(Fakes.HealthyWired(), a => a with { LinkMbps = 101 }), ProblemId.Cable));
        }
        [Fact] public void Cable_not_reported_for_non_gigabit_adapter_or_wifi_or_unreadable_speed()
        {
            Assert.False(Has(Adapter(Fakes.HealthyWired(), a => a with { LinkMbps = 100, SupportsGigabit = false }), ProblemId.Cable));
            Assert.False(Has(Adapter(Fakes.HealthyWifi(), a => a with { LinkMbps = 54 }), ProblemId.Cable));
            Assert.False(Has(Adapter(Fakes.HealthyWired(), a => a with { LinkMbps = 0 }), ProblemId.Cable));
        }

        // ---- SlowSegment ----
        [Fact] public void SlowSegment_wired_gateway_5_no_5_1_yes()
        {
            Measurements With(double ms) => Fakes.HealthyWired() with
            {
                Path = Fakes.HealthyWired().Path with { Gateway = Ping(ms), IspHop = Ping(ms + 30), Anchor = Ping(ms + 30) },
            };
            Assert.False(Has(With(5), ProblemId.SlowSegment));
            var p = Find(With(5.1), ProblemId.SlowSegment)!;
            Assert.False(p.CanFix);
            Assert.False(p.CheckedByDefault);
        }

        // ---- 전체 ----
        [Fact] public void Managed_pc_never_offers_fix()
        {
            var m = Fakes.HealthyWired() with
            {
                Pc = Fakes.HealthyWired().Pc with
                {
                    IsManaged = true,
                    Proxy = new ProxyInfo(true, "x", false, false),
                    AutoTuning = new AutoTuningInfo("disabled", false),
                    Sharing = new UpdateSharing(9, 1, false),
                },
                Dns = new DnsMeasure(R("current", 10, 0, null), new List<DnsServerResult> { R("cloudflare", 10, 10, 12) }),
            };
            var problems = Run(m);
            Assert.True(problems.Count >= 4);
            Assert.All(problems, p => { Assert.False(p.CanFix); Assert.False(p.CheckedByDefault); });
        }

        [Fact] public void Healthy_pc_has_no_problems_and_is_Healthy()
        {
            var r = ReportJudge.Build(Fakes.HealthyWired(), System.DateTime.Now);
            Assert.Empty(r.Problems);
            Assert.Equal(Overall.Healthy, r.Overall);
            Assert.Equal(Overall.Healthy, ReportJudge.Build(Fakes.HealthyWifi(), System.DateTime.Now).Overall);
        }

        [Fact] public void Problems_are_ordered_like_the_enum()
        {
            var m = Pc(Fakes.HealthyWired(), p => p with
            {
                UsageMbps = 9,
                AutoTuning = new AutoTuningInfo("disabled", false),
                Proxy = new ProxyInfo(true, "x", false, false),
            });
            var ids = Run(m).Select(p => (int)p.Id).ToList();
            Assert.Equal(ids.OrderBy(x => x).ToList(), ids);
            Assert.True(ids.Count >= 3);
        }

        // ---- round 1 review ----
        static Measurements DeadDnsM(Measurements m) =>
            Dns(m, R("current", 10, 0, null), R("cloudflare", 10, 10, 12));
        static Measurements SlowDnsM(Measurements m) =>
            Dns(m, R("current", 10, 10, 90), R("cloudflare", 10, 10, 12));

        [Fact] public void Dead_dns_under_vpn_is_not_reported_and_not_offline()
        {
            var m = Pc(DeadDnsM(Fakes.HealthyWired()), p => p with { VpnActive = true });
            Assert.False(Has(m, ProblemId.Dns));
            var r = ReportJudge.Build(m, System.DateTime.Now);
            Assert.Equal(Overall.Healthy, r.Overall);
            Assert.False(ReportJudge.BlockedByPcSettings(r));
        }

        [Fact] public void Dead_dns_with_encrypted_dns_is_not_reported_and_not_offline()
        {
            var m = SetDnsCfg(DeadDnsM(Fakes.HealthyWired()), d => d with { Encrypted = true });
            Assert.False(Has(m, ProblemId.Dns));
            var r = ReportJudge.Build(m, System.DateTime.Now);
            Assert.Equal(Overall.Healthy, r.Overall);
            Assert.False(ReportJudge.BlockedByPcSettings(r));
        }

        [Fact] public void Slow_dns_under_vpn_or_encrypted_stays_guide_only()
        {
            var vpn = Find(Pc(SlowDnsM(Fakes.HealthyWired()), p => p with { VpnActive = true }), ProblemId.Dns)!;
            var enc = Find(SetDnsCfg(SlowDnsM(Fakes.HealthyWired()), d => d with { Encrypted = true }), ProblemId.Dns)!;
            Assert.False(vpn.CanFix);
            Assert.False(enc.CanFix);
        }

        [Fact] public void Weak_wifi_radio_on_cabled_pc_is_no_wifi_problem()
        {
            var m = Pc(Fakes.HealthyWired(), p => p with { Wifi = new WifiInfo(10, true, false) });
            Assert.False(Has(m, ProblemId.Wifi));
        }

        [Fact] public void Vpn_with_all_sites_failed_is_not_a_vpn_problem_by_sites() =>
            Assert.False(Has(Vpn(200, null, null, null, null), ProblemId.Vpn));

        [Fact] public void Vpn_with_all_sites_failed_but_slow_download_is_still_a_problem() =>
            Assert.True(Has(Vpn(5, null, null, null, null), ProblemId.Vpn));

        [Fact] public void RouterIsp_slow_alone_gives_SlowSegment()
        {
            var m = Fakes.HealthyWired();
            m = m with { Path = m.Path with { IspHop = new PingStats(Thresholds.PingCount, Thresholds.PingCount, 50), Anchor = new PingStats(Thresholds.PingCount, Thresholds.PingCount, 55) } };
            var seg = SegmentJudge.Judge(m).Status;
            Assert.Equal(SegmentStatus.Normal, seg[Segment.PcRouter]);
            Assert.Equal(SegmentStatus.Slow, seg[Segment.RouterIsp]);
            Assert.True(Has(m, ProblemId.SlowSegment));
        }

        [Fact] public void Managed_pc_with_dead_proxy_stays_offline_without_fix()
        {
            var m = Pc(Fakes.HealthyWired(), p => p with { IsManaged = true, Proxy = new ProxyInfo(true, "x", false, false) });
            Assert.False(Find(m, ProblemId.Proxy)!.CanFix);
            Assert.Equal(Overall.Offline, ReportJudge.Build(m with { WebWorks = false }, System.DateTime.Now).Overall);
        }

        [Fact] public void Vpn_problem_present_even_when_segments_are_unknown()
        {
            var m = Vpn(5, 20, 20, 20, 20);
            var r = ReportJudge.Build(m, System.DateTime.Now);
            Assert.DoesNotContain(SegmentStatus.Slow, r.Segments.Values);
            Assert.Contains(r.Problems, p => p.Id == ProblemId.Vpn);
        }

        [Fact] public void Ipv6_only_manual_dns_counts_as_manual()
        {
            var slow = SetDnsCfg(SlowDnsM(Fakes.HealthyWired()), d => d with { V6Manual = true });
            Assert.False(Find(slow, ProblemId.Dns)!.CanFix);
            var dead = SetDnsCfg(DeadDnsM(Fakes.HealthyWired()), d => d with { V6Manual = true });
            var p = Find(dead, ProblemId.Dns)!;
            Assert.True(p.CanFix);
            Assert.False(p.CheckedByDefault);
        }
    }
}
