using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Judging
{
    public class SegmentJudgeTests
    {
        const SegmentStatus N = SegmentStatus.Normal, S = SegmentStatus.Slow, U = SegmentStatus.Unknown, B = SegmentStatus.Broken;

        static PingStats Ping(double ms) => new PingStats(Thresholds.PingCount, Thresholds.PingCount, ms);
        static PingStats Lossy(int lost, double ms = 5) => new PingStats(Thresholds.PingCount, Thresholds.PingCount - lost, ms);
        static readonly PingStats Silent = new PingStats(Thresholds.PingCount, 0, null);

        static Measurements WithPath(Measurements m, System.Func<PathMeasure, PathMeasure> f) => m with { Path = f(m.Path) };
        static Measurements WithPc(Measurements m, System.Func<PcState, PcState> f) => m with { Pc = f(m.Pc) };
        static Measurements WithSites(Measurements m, params double?[] ms) =>
            m with { Sites = ms.Select((v, i) => new SiteMeasure("s" + (i + 1) + ".example", v)).ToList() };

        static void Expect(Measurements m, SegmentStatus pc, SegmentStatus isp, SegmentStatus site)
        {
            var r = SegmentJudge.Judge(m);
            Assert.Equal(pc, r.Status[Segment.PcRouter]);
            Assert.Equal(isp, r.Status[Segment.RouterIsp]);
            Assert.Equal(site, r.Status[Segment.IspSite]);
        }

        [Fact] public void Healthy_wired() => Expect(Fakes.HealthyWired(), N, N, N);
        [Fact] public void Healthy_wifi() => Expect(Fakes.HealthyWifi(), N, N, N);

        [Fact]
        public void Wifi_latency_20_is_ok_21_is_slow()
        {
            var ok = WithPath(Fakes.HealthyWifi(), p => p with { Gateway = Ping(20), IspHop = Ping(25) });
            var slow = WithPath(Fakes.HealthyWifi(), p => p with { Gateway = Ping(21), IspHop = Ping(51), Anchor = Ping(51) });
            Expect(ok, N, N, N);
            Assert.Equal(S, SegmentJudge.Judge(slow).Status[Segment.PcRouter]);
        }

        [Fact]
        public void Wired_latency_5_is_ok_6_is_slow()
        {
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Ping(5), IspHop = Ping(8) }), N, N, N);
            Assert.Equal(S, SegmentJudge.Judge(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Ping(6), IspHop = Ping(36), Anchor = Ping(36) })).Status[Segment.PcRouter]);
        }

        /// <summary>장비는 자기에게 온 질문에는 늦게 답하면서도 지나가는 데이터는 빨리 넘겨준다. 더 먼 곳이 제 기준 안이면 느린 것이 아니다.
        /// 더 먼 곳의 기준은 공유기 기준 + 30ms다(유선 35, 와이파이 50).</summary>
        [Theory]
        [InlineData(false, 60d, 35d, 90d, false)]
        [InlineData(false, 60d, 36d, 35d, false)]
        [InlineData(false, 60d, 36d, 36d, true)]
        [InlineData(false, 60d, null, 35d, false)]
        [InlineData(false, 60d, null, null, true)]
        [InlineData(true, 60d, 50d, null, false)]
        [InlineData(true, 60d, 51d, 51d, true)]
        public void Router_that_answers_late_but_forwards_fast_is_not_slow(bool wifi, double gateway, double? hop, double? anchor, bool isSlow)
        {
            PingStats Far(double? ms) => ms is double v ? Ping(v) : Silent;
            var m = WithPath(wifi ? Fakes.HealthyWifi() : Fakes.HealthyWired(), p => p with { Gateway = Ping(gateway), IspHop = Far(hop), Anchor = Far(anchor) });
            Assert.Equal(isSlow ? S : N, SegmentJudge.Judge(m).Status[Segment.PcRouter]);
        }

        [Theory]
        [InlineData(false, 35d, N)]
        [InlineData(false, 36d, S)]
        [InlineData(false, null, S)]
        [InlineData(true, 50d, N)]
        [InlineData(true, 51d, S)]
        public void Provider_device_that_answers_late_but_forwards_fast_is_not_slow(bool wifi, double? anchor, object expected) =>
            Expect(WithPath(wifi ? Fakes.HealthyWifi() : Fakes.HealthyWired(), p => p with { IspHop = Ping(120), Anchor = anchor is double ms ? Ping(ms) : Silent }), N, (SegmentStatus)expected, N);

        /// <summary>손실 규칙은 지연과 따로다. 먼 곳의 지연이 빨라도 손실이 거기까지 보이면 느린 것이다.</summary>
        [Fact]
        public void Fast_far_target_does_not_hide_loss()
        {
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10, 60), IspHop = Lossy(10, 8), Anchor = Lossy(10, 15) }), S, U, N);
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Lossy(10, 90), Anchor = Lossy(10, 15) }), N, S, N);
        }

        [Fact]
        public void Loss_only_at_router_is_normal() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10) }), N, N, N);

        [Fact]
        public void Loss_seen_downstream_is_slow() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10), IspHop = Lossy(10), Anchor = Lossy(10) }), S, U, N);

        [Fact]
        public void Loss_with_downstream_fully_silent_is_not_evidence() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10), IspHop = Silent, Anchor = Silent }), N, N, N);

        [Fact]
        public void Loss_downstream_below_half_rate_is_not_evidence() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10), Anchor = Lossy(2) }), N, N, N);

        [Fact]
        public void Isp_loss_seen_at_anchor_is_slow() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Lossy(10), Anchor = Lossy(10) }), N, S, N);

        [Fact]
        public void Silent_router_but_online() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Silent }), U, N, N);

        [Fact]
        public void Isp_extra_30_is_ok_31_is_slow()
        {
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(31) }), N, N, N);
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(32), Anchor = Ping(36) }), N, S, N);
        }

        [Fact]
        public void Download_9_is_slow()
        {
            var r = SegmentJudge.Judge(Fakes.HealthyWired() with { DownloadMbps = 9 });
            Assert.Equal(N, r.Status[Segment.PcRouter]);
            Assert.Equal(S, r.Status[Segment.RouterIsp]);
            Assert.True(r.DownloadWasReason);
        }

        [Fact]
        public void Download_10_is_ok() => Expect(Fakes.HealthyWired() with { DownloadMbps = 10 }, N, N, N);

        [Fact]
        public void Download_9_with_app_usage()
        {
            var m = WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { UsageMbps = 6 });
            Expect(m, N, U, N);
            Assert.False(SegmentJudge.Judge(m).DownloadWasReason);
        }

        [Fact]
        public void Download_9_on_slow_link() =>
            Expect(WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { Adapter = p.Adapter! with { LinkMbps = 20 } }), N, U, N);

        [Fact]
        public void Download_9_with_vpn_is_unknown() =>
            Expect(WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { VpnActive = true }), N, U, N);

        [Fact]
        public void Download_9_with_restricted_autotuning_is_unknown() =>
            Expect(WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { AutoTuning = new AutoTuningInfo("restricted", false) }), N, U, N);

        [Fact]
        public void Download_9_with_update_upload_is_unknown() =>
            Expect(WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { Sharing = new UpdateSharing(2, 1, false) }), N, U, N);

        [Fact]
        public void Download_9_with_weak_wifi_is_unknown() =>
            Expect(WithPc(Fakes.HealthyWifi() with { DownloadMbps = 9 }, p => p with { Wifi = new WifiInfo(40, false, false) }), N, U, N);

        [Fact]
        public void Download_9_when_router_slow_is_unknown()
        {
            var m = WithPath(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { Gateway = Ping(6), IspHop = Ping(36), Anchor = Ping(36) });
            Expect(m, S, U, N);
        }

        [Fact] public void Download_null() => Expect(Fakes.HealthyWired() with { DownloadMbps = null }, N, N, N);

        [Fact]
        public void Ambiguous_slow_becomes_unknown()
        {
            var r = SegmentJudge.Judge(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(32), Anchor = Ping(36), HopsAmbiguous = true }));
            Assert.Equal(U, r.Status[Segment.RouterIsp]);
            Assert.False(r.DownloadWasReason);
        }

        [Fact]
        public void Ambiguous_fast_stays_normal() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { HopsAmbiguous = true }), N, N, N);

        [Fact]
        public void Vpn_active_turns_slow_into_unknown() =>
            Expect(WithPc(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(32), Anchor = Ping(36) }), p => p with { VpnActive = true }), N, U, N);

        [Fact]
        public void Hop_silent_with_good_download_is_normal() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Silent }), N, N, N);

        [Fact]
        public void Hop_missing_with_good_download_is_normal() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { IspHop = null }), N, N, N);

        [Fact]
        public void Hop_silent_with_null_download_is_unknown() =>
            Expect(WithPath(Fakes.HealthyWired() with { DownloadMbps = null }, p => p with { IspHop = Silent }), N, U, N);

        [Fact]
        public void Hop_silent_with_slow_download_is_slow() =>
            Expect(WithPath(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { IspHop = Silent }), N, S, N);

        [Fact]
        public void Two_slow_sites()
        {
            var r = SegmentJudge.Judge(WithSites(Fakes.HealthyWired(), 301, 301, 20, 20));
            Assert.Equal(S, r.Status[Segment.IspSite]);
            Assert.Null(r.SlowSite);
        }

        [Fact]
        public void One_slow_site()
        {
            var r = SegmentJudge.Judge(WithSites(Fakes.HealthyWired(), 20, 301, 20, 20));
            Assert.Equal(N, r.Status[Segment.IspSite]);
            Assert.Equal("s2.example", r.SlowSite);
        }

        [Fact]
        public void Site_300_is_ok() => Expect(WithSites(Fakes.HealthyWired(), 300, 300, 300, 300), N, N, N);

        [Fact]
        public void Failed_sites_count_as_slow()
        {
            Expect(WithSites(Fakes.HealthyWired(), null, null, 20, 20), N, N, S);
            var r = SegmentJudge.Judge(WithSites(Fakes.HealthyWired(), null, 20, 20, 20));
            Assert.Equal(N, r.Status[Segment.IspSite]);
            Assert.Equal("s1.example", r.SlowSite);
        }

        [Fact]
        public void All_sites_failing_is_unknown() => Expect(WithSites(Fakes.HealthyWired(), null, null, null, null), N, N, U);

        [Fact]
        public void Empty_site_list_is_unknown() => Expect(WithSites(Fakes.HealthyWired()), N, N, U);

        [Fact]
        public void Site_slow_after_subtracting_hop_is_slow() =>
            Expect(WithSites(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(32), Anchor = Ping(36) }), 500, 500, 20, 20), N, S, S);

        [Fact]
        public void Site_slow_only_before_subtracting_is_unknown() =>
            Expect(WithSites(WithPath(Fakes.HealthyWired(), p => p with { IspHop = Ping(32), Anchor = Ping(36) }), 320, 320, 20, 20), N, S, U);

        [Fact]
        public void Ambiguous_hops_site_slow_becomes_unknown() =>
            Expect(WithPath(WithSites(Fakes.HealthyWired(), 301, 301, 20, 20), p => p with { HopsAmbiguous = true }), N, N, U);

        [Fact]
        public void No_gateway_and_offline_is_broken()
        {
            var offline = WithPath(Fakes.HealthyWired(), p => p with { Online = false });
            Expect(WithPc(offline, p => p with { Adapter = p.Adapter! with { Gateway = null } }), B, U, U);
            Expect(WithPc(offline, p => p with { Adapter = null }), B, U, U);
        }

        [Fact]
        public void No_gateway_but_online_is_judged_like_a_silent_gateway()
        {
            var online = WithPath(Fakes.HealthyWired(), p => p with { Gateway = new PingStats(0, 0, null) });
            var noGateway = WithPc(online, p => p with { Adapter = p.Adapter! with { Gateway = null } });
            var noAdapter = WithPc(online, p => p with { Adapter = null });
            foreach (var m in new[] { noGateway, noAdapter })
            {
                Expect(m, U, N, N);
                Expect(m with { DownloadMbps = 9 }, U, U, N);
                Expect(WithPath(m, p => p with { IspHop = Lossy(10), Anchor = Lossy(10) }), U, S, N);
                Expect(WithSites(m, 301, 301, 20, 20), U, N, S);
            }
        }

        [Fact]
        public void No_gateway_ignores_gateway_pings() =>
            Expect(WithPc(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Ping(1), IspHop = Ping(40) }), p => p with { Adapter = null }), U, N, N);

        [Fact] public void Download_9_with_unreadable_usage_is_unknown() =>
            ExpectDownload9Unknown(WithPc(Fakes.HealthyWired(), p => p with { UsageMbps = null }));

        [Fact]
        public void Offline_behind_router() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Online = false }), N, B, U);

        [Fact]
        public void Offline_with_silent_gateway() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Online = false, Gateway = Silent }), B, U, U);

        static void ExpectDownload9Unknown(Measurements m)
        {
            var r = SegmentJudge.Judge(m with { DownloadMbps = 9 });
            Assert.Equal(U, r.Status[Segment.RouterIsp]);
            Assert.False(r.DownloadWasReason);
        }

        [Fact] public void Download_9_with_unreadable_wifi_signal_is_unknown() =>
            ExpectDownload9Unknown(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(null, null, true) }));

        [Fact] public void Download_9_with_wifi_adapter_but_no_wifi_info_is_unknown() =>
            ExpectDownload9Unknown(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = null }));

        [Fact] public void Download_9_with_unknown_autotuning_is_unknown() =>
            ExpectDownload9Unknown(WithPc(Fakes.HealthyWired(), p => p with { AutoTuning = new AutoTuningInfo("unknown", false) }));

        [Fact] public void Download_9_with_unreadable_upload_is_unknown() =>
            ExpectDownload9Unknown(WithPc(Fakes.HealthyWired(), p => p with { Sharing = new UpdateSharing(null, null, false) }));

        [Fact]
        public void Download_9_on_wired_pc_without_wifi_info_is_still_slow()
        {
            var r = SegmentJudge.Judge(WithPc(Fakes.HealthyWired() with { DownloadMbps = 9 }, p => p with { Wifi = null }));
            Assert.Equal(S, r.Status[Segment.RouterIsp]);
            Assert.True(r.DownloadWasReason);
        }

        [Fact] public void Good_download_with_unreadable_causes_is_normal() =>
            Expect(WithPc(Fakes.HealthyWifi(), p => p with { Wifi = null, AutoTuning = new AutoTuningInfo("unknown", false), Sharing = new UpdateSharing(null, null, false) }), N, N, N);

        [Fact]
        public void Gateway_loss_confirmed_by_anchor_alone() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Lossy(10), IspHop = null, Anchor = Lossy(10) }), S, N, N);

        [Fact]
        public void Silent_gateway_with_hop_loss() =>
            Expect(WithPath(Fakes.HealthyWired(), p => p with { Gateway = Silent, IspHop = Lossy(10), Anchor = Lossy(10) }), U, S, N);

        [Fact]
        public void Never_throws_on_odd_input()
        {
            var zero = new PingStats(0, 0, null);
            var m = WithSites(WithPath(Fakes.HealthyWired(), p => p with { Gateway = zero, IspHop = zero, Anchor = zero }));
            Expect(m, U, N, U);
            Expect(m with { DownloadMbps = null }, U, U, U);
        }

        [Fact]
        public void Conditions_are_false_for_unknown_readings()
        {
            var m = WithPc(Fakes.HealthyWifi(), p => p with { Wifi = new WifiInfo(null, null, true), AutoTuning = new AutoTuningInfo("unknown", false), Sharing = new UpdateSharing(null, null, false) });
            Assert.False(Conditions.AutoTuningRestricted(m));
            Assert.False(Conditions.UpdateUploading(m));
            Assert.False(Conditions.WifiWeak(m, true));
            Assert.False(Conditions.AnyOtherCause(m, false));
        }
    }
}
