using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class ResultModelTests
    {
        static ResultModel Model(Report r) => new ResultModel(r, new AppFinder(), () => { });

        [Fact]
        public void Map_says_each_status_in_words_and_shapes()
        {
            var items = Model(Reports.Offline(true)).Segments;
            Assert.Equal(new[] { "정상", "끊김", "확인할 수 없음" }, items.Select(s => s.Word));
            Assert.Equal(new[] { LineKind.Normal, LineKind.Broken, LineKind.Unknown }, items.Select(s => s.Line));
            Assert.Equal("공유기와 통신사 사이: 끊김", items[1].SpokenName);
            Assert.Equal("느림", Model(Reports.SlowRouter(true)).Segments[0].Word);
        }

        public static IEnumerable<object[]> FirstAdvice() => new[]
        {
            new object[] { Reports.WeakWifi(), "와이파이 신호가 약해요" },
            new object[] { Reports.SlowWifi24(), "와이파이가 느린 쪽(2.4GHz)에 연결돼 있어요" },
            new object[] { Reports.SlowRouter(true), "공유기까지 가는 길이 느려요" },
            new object[] { Reports.SlowIsp(), "통신사로 가는 길이 느려요" },
            new object[] { Reports.SlowSites(), "여러 사이트가 늦게 연결돼요" },
            new object[] { Reports.OneSlowSite(), "네이버 한 곳만 늦게 연결돼요" },
            new object[] { Reports.Offline(false, true), "공유기에 연결되지 않아요" },
            new object[] { Reports.Offline(true), "공유기까지는 되는데 그다음이 끊겼어요" },
            new object[] { Reports.Vpn(), "VPN 때문일 수 있어요" },
            new object[] { Reports.AppUsage(), "앱이 인터넷을 많이 쓰고 있어요" },
            new object[] { Reports.Cable(), "랜선 연결 속도가 낮아요" },
        };

        [Theory, MemberData(nameof(FirstAdvice), DisableDiscoveryEnumeration = true)]
        internal void Advice_explains_what_was_found(Report r, string title)
        {
            var advice = Model(r).Advice;
            Assert.Equal(title, advice[0].Title);
            Assert.Single(advice); // 같은 일을 두 번 말하지 않는다
        }

        public static IEnumerable<object[]> Places() => new[]
        {
            new object[] { Reports.AppUsage(), Place.Pc },
            new object[] { Reports.Vpn(), Place.Pc },
            new object[] { Reports.ProfileDns(true), Place.Pc },
            new object[] { Reports.WeakWifi(), Place.PcRouter },
            new object[] { Reports.Cable(), Place.PcRouter },
            new object[] { Reports.SlowRouter(true), Place.PcRouter },
            new object[] { Reports.Offline(false, true), Place.PcRouter },
            new object[] { Reports.SlowIsp(), Place.RouterIsp },
            new object[] { Reports.Offline(true), Place.RouterIsp },
            new object[] { Reports.SlowSites(), Place.IspSite },
            new object[] { Reports.OneSlowSite(), Place.Site },
        };

        [Theory, MemberData(nameof(Places), DisableDiscoveryEnumeration = true)]
        internal void Advice_is_shown_where_it_happens(Report r, Place place) => Assert.Equal(place, Model(r).Advice[0].Place);

        [Fact]
        public void Every_advice_is_on_the_map_once()
        {
            foreach (var r in Reports.All())
            {
                var m = Model(r);
                var shown = m.PcAdvice.Concat(m.Segments.SelectMany(s => s.Advice)).Concat(m.SiteAdvice).ToList();
                Assert.Equal(m.Advice.Count, shown.Count);
                Assert.Empty(m.Advice.Except(shown));
                Assert.Equal(m.UnknownNote == null ? 0 : 1, m.Segments.Count(s => s.Comment != null));
                Assert.All(m.Segments.Where(s => s.Comment != null), s => Assert.Equal((LineKind.Unknown, m.UnknownNote), (s.Line, s.Comment)));
            }
        }

        [Fact]
        public void Every_problem_is_either_fixable_or_explained()
        {
            foreach (var r in Reports.All())
            {
                var m = Model(r);
                Assert.Equal(r.Problems.Where(p => p.CanFix).Select(p => p.Id), m.Fixes.Select(f => f.Id));
                int guided = r.Problems.Count(p => !p.CanFix && p.Id != ProblemId.SlowSegment);
                Assert.True(m.Advice.Count >= guided);
                if (r.Overall != Overall.Healthy) Assert.True(m.Advice.Count + m.Fixes.Count > 0, m.Headline);
            }
        }

        [Fact]
        public void Only_the_app_usage_advice_can_look_for_the_app()
        {
            Assert.NotNull(Model(Reports.AppUsage()).Advice.Single().App);
            Assert.All(Model(Reports.WeakWifi()).Advice, a => Assert.Null(a.App));
        }

        [Fact]
        public void Desktop_checks_the_address_server_and_a_laptop_does_not_but_warns()
        {
            var desktop = Model(Reports.Fixable()).Fixes[0];
            var laptop = Model(Reports.Laptop()).Fixes[0];
            Assert.Equal((ProblemId.Dns, true), (desktop.Id, desktop.IsChecked));
            Assert.Empty(desktop.Cautions);
            Assert.False(laptop.IsChecked);
            Assert.Equal("카페나 학교 와이파이에서는 로그인 화면이 안 뜰 수 있어요. 그럴 때는 되돌리기를 누르세요", Assert.Single(laptop.Cautions));
            Assert.Contains("Cloudflare", desktop.Body);
        }

        [Fact]
        public void A_hand_set_address_server_that_is_dead_explains_why_it_is_unchecked()
        {
            Assert.Empty(Model(Reports.ProfileDns(true)).Fixes);
            Assert.Contains(Model(Reports.ProfileDns(true)).Advice, a => a.Body.Contains("윈도우 설정") && a.Body.Contains("직접 정해 둔"));
            var fix = Model(Reports.ManualDns(true)).Fixes.Single();
            Assert.False(fix.IsChecked);
            Assert.Contains("직접 정해 둔", Assert.Single(fix.Cautions));
        }

        [Fact]
        public void Extra_data_use_is_announced_only_when_speed_will_be_measured_again()
        {
            var once = Reports.Fixable();
            FixItem Tuning(Report r) => Model(r).Fixes.Single(f => f.Id == ProblemId.AutoTuning);
            Assert.Empty(Tuning(once).Cautions);
            Assert.Contains("100MB", Assert.Single(Tuning(once with { Downloads = new double?[] { 45, 46 } }).Cautions));
        }

        [Fact]
        public void Speed_is_shown_as_measured()
        {
            Assert.Contains("약 200메가", Model(Reports.Healthy()).Speed);
            Assert.Contains("확인할 수 없", Model(Reports.Of(Fakes.HealthyWired() with { DownloadMbps = null })).Speed);
            Assert.Null(Model(Reports.Offline(true)).Speed);
            Assert.Null(Model(Reports.DeadProxy()).Speed);
        }

        [Fact]
        public void Unknown_segments_are_explained()
        {
            Assert.Null(Model(Reports.Healthy()).UnknownNote);
            Assert.Equal(Copy.UnknownOrdinary, Model(Reports.Unknown()).UnknownNote);
            Assert.Equal(Copy.UnknownAfterPcProblem, Model(Reports.Of(Reports.AppUsage().Data with { DownloadMbps = 4 })).UnknownNote);
            var lossy = Reports.SlowRouter(true).Data;
            lossy = lossy with { Path = lossy.Path with { Gateway = new PingStats(50, 48, 48), IspHop = new PingStats(50, 47, 52), Anchor = new PingStats(50, 47, 58) } };
            Assert.Equal(Copy.UnknownAfterSlow, Model(Reports.Of(lossy)).UnknownNote);
            var gap = Reports.SlowIsp();
            gap = gap with { Segments = new Dictionary<Segment, SegmentStatus> { [Segment.PcRouter] = SegmentStatus.Unknown, [Segment.RouterIsp] = SegmentStatus.Slow, [Segment.IspSite] = SegmentStatus.Unknown } };
            Assert.Equal(new[] { null, null, Copy.UnknownAfterSlow }, Model(gap).Segments.Select(s => s.Comment)); // "앞 구간이 느려서"는 느린 구간 뒤에
            var silent = Reports.AppUsage().Data;
            silent = silent with { DownloadMbps = 4, Path = silent.Path with { Gateway = new PingStats(50, 0, null) } };
            Assert.Equal(new[] { null, Copy.UnknownAfterPcProblem, null }, Model(Reports.Of(silent)).Segments.Select(s => s.Comment)); // 공유기가 답하지 않는 것은 PC 문제 때문이 아니다
            Assert.Null(Model(Reports.Offline(true)).UnknownNote); // 앞이 끊긴 것으로 이미 설명된다
        }
    }

    public class DetailsModelTests
    {
        static string All(Report r, FixRun? fix = null) =>
            string.Join("\n", new DetailsModel(r, fix).Groups.SelectMany(g => g.Rows.Select(x => $"{g.Title}/{x.Name}/{x.Value}")));

        [Fact]
        public void Numbers_and_units_are_in_the_details()
        {
            string text = All(Reports.Fixable(), Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms")));
            foreach (string part in new[] { "중앙값 1 ms, 손실 0/50", "84 ms, 응답 10/10", "200 Mbps", "Cloudflare DNS/12 ms", "84 ms → 12 ms", "disabled", "site1.example/20 ms" })
                Assert.Contains(part, text);
        }

        [Fact]
        public void Never_shows_addresses_or_names()
        {
            foreach (var r in Reports.All())
            {
                string text = All(r);
                Assert.NotEqual("", text);
                foreach (string hidden in new[] { "192.168.", "203.0.113.", "eth0", "wifi0", "adapter" }) Assert.DoesNotContain(hidden, text);
            }
        }

        [Fact]
        public void Location_help_only_when_windows_denied_the_wifi_signal()
        {
            Assert.True(new DetailsModel(Reports.WifiDenied(), null).IsWifiDenied);
            Assert.Contains("확인할 수 없음", All(Reports.WifiDenied()));
            Assert.False(new DetailsModel(Reports.WeakWifi(), null).IsWifiDenied);
            Assert.Contains("32%", All(Reports.WeakWifi()));
            Assert.False(new DetailsModel(Reports.Healthy(), null).IsWifiDenied);
        }

        [Fact]
        public void Unmeasured_values_say_so()
        {
            string text = All(Reports.Offline(false, null));
            Assert.Contains("공유기/응답 없음", text);
            Assert.Contains("다운로드 속도/확인할 수 없음", text);
        }
    }
}
