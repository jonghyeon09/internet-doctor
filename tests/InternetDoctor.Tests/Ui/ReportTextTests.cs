using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class ReportTextTests
    {
        const string Marker = "PRIVATE-MARKER-";
        const string Unknown = "확인할 수 없음";
        static readonly string[] Known = new[] { "cloudflare", "google", "kt", "disabled", "highlyrestricted", "restricted", "normal", "experimental" }.Concat(SiteProbe.Hosts).ToArray();

        static string[] Lines(Report r) => ReportText.Build(r).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);

        [Fact]
        public void Contains_time_and_all_segments()
        {
            var report = Reports.Fixable();
            var lines = Lines(report);
            Assert.Equal(Copy.Headline(report), lines[0]);
            Assert.Contains("검사 시각: 2026-12-19 14:05", lines);
            foreach (var segment in new[] { Segment.PcRouter, Segment.RouterIsp, Segment.IspSite })
            {
                Assert.Contains(Copy.SegmentName(segment) + ": 정상", lines);
                Assert.Contains(lines, l => l.StartsWith(Copy.SegmentName(segment) + " 응답: 중앙값 "));
            }
            Assert.Contains("연결 방식: 유선", lines);
            Assert.Contains("연결 속도: 1000 Mbps", lines);
            Assert.Contains("다운로드 속도: 200 Mbps", lines);
            Assert.Contains("현재 DNS: 84 ms, 응답 10/10", lines);
            Assert.Contains("Cloudflare DNS: 12 ms, 응답 10/10", lines);
            Assert.Contains("TCP 자동 조정: disabled", lines);
            Assert.Contains(lines, l => l.StartsWith("찾은 문제: ") && l.Contains("Cloudflare"));
        }

        [Fact]
        public void Segments_show_median_and_loss()
        {
            var lines = Lines(Reports.SlowRouter(false));
            Assert.Contains("내 PC와 공유기 사이: 느림", lines);
            Assert.Contains("내 PC와 공유기 사이 응답: 중앙값 48 ms, 손실 0/50", lines);
        }

        [Fact]
        public void Wifi_adds_signal_and_band()
        {
            var lines = Lines(Reports.WeakWifi());
            Assert.Contains("연결 방식: 와이파이", lines);
            Assert.Contains("와이파이 신호: 32%", lines);
            Assert.Contains("와이파이 대역: 2.4GHz", lines);
            Assert.DoesNotContain(Lines(Reports.Healthy()), l => l.StartsWith("와이파이 신호"));
        }

        [Fact]
        public void Both_downloads_are_listed_when_there_are_two()
        {
            var r = Reports.Fixable() with { Downloads = new double?[] { 91.4, null } };
            var lines = Lines(r);
            Assert.Contains("다운로드 속도 1: 91 Mbps", lines);
            Assert.Contains("다운로드 속도 2: " + Unknown, lines);
            Assert.DoesNotContain(lines, l => l.StartsWith("다운로드 속도:"));
        }

        [Fact]
        public void Unknown_values_say_확인할_수_없음()
        {
            var m = Fakes.HealthyWifi();
            var r = Reports.Of(m with
            {
                Pc = m.Pc with { Adapter = m.Pc.Adapter! with { LinkMbps = 0 }, Wifi = new WifiInfo(null, null, true), UsageMbps = null, Sharing = new UpdateSharing(null, null, false), AutoTuning = new AutoTuningInfo("unknown", false) },
                Path = m.Path with { IspHop = null },
                Dns = new DnsMeasure(new DnsServerResult("current", 0, 0, null), new[] { new DnsServerResult("google", 0, 0, null) }),
                DownloadMbps = null,
                Sites = new[] { new SiteMeasure("www.naver.com", null) },
            });
            var lines = Lines(r);
            foreach (var label in new[] { "와이파이 대역", "공유기와 통신사 사이 응답", "현재 DNS", "Google DNS", "다운로드 속도",
                "TCP 자동 조정", "업데이트 공유 업로드", "재기 전 PC 사용량" })
                Assert.Contains(label + ": " + Unknown, lines);
            Assert.Contains("와이파이 신호: 확인할 수 없음(위치 권한 꺼짐)", lines);
            Assert.Contains("사이트 연결 시간 www.naver.com: 응답 없음", lines);
            Assert.DoesNotContain(lines, l => l.Contains("0%") || l.Contains("100%") || l.Contains(": 0 "));
            Assert.Contains(lines, l => l == "연결 방식: 와이파이");

            var noAdapter = Lines(Reports.Offline(false, null));
            Assert.Contains("연결 방식: " + Unknown, noAdapter);
            Assert.Contains("연결 속도: " + Unknown, noAdapter);
        }

        [Fact]
        public void Nothing_asked_is_unknown_not_total_loss()
        {
            var m = Fakes.HealthyWired();
            var lines = Lines(Reports.Of(m with { Path = m.Path with { Anchor = new PingStats(0, 0, null) }, Dns = m.Dns with { Current = new DnsServerResult("current", 0, 0, null) } }));
            Assert.Contains("통신사와 사이트 사이 응답: " + Unknown, lines);
            Assert.Contains("현재 DNS: " + Unknown, lines);
            Assert.DoesNotContain(lines, l => l.Contains("손실 0/0") || l.Contains("0/0"));
        }

        [Fact]
        public void Proof_is_told_only_when_it_was_measured()
        {
            Assert.DoesNotContain(Lines(Reports.Healthy()), l => l.StartsWith("윈도우로 주소 찾기") || l.StartsWith("PC 설정대로 웹 접속"));
            foreach (var (works, word) in new[] { (true, "됨"), (false, "안 됨") })
            {
                var dns = Lines(Reports.DeadDns(works));
                Assert.Contains("윈도우로 주소 찾기: " + word, dns);
                Assert.Contains("현재 DNS: 응답 없음, 응답 0/10", dns);
                Assert.Equal(!works, dns[0] == "PC 설정 때문에 인터넷이 안 돼요");
                Assert.Contains("PC 설정대로 웹 접속: " + word, Lines(Reports.DeadProxy(works)));
                Assert.Contains(new DetailsModel(Reports.DeadDns(works), null).Groups.SelectMany(g => g.Rows), x => x.Name == "윈도우로 주소 찾기" && x.Value == word);
                Assert.Contains(new DetailsModel(Reports.DeadProxy(works), null).Groups.SelectMany(g => g.Rows), x => x.Name == "PC 설정대로 웹 접속" && x.Value == word);
            }
        }

        [Fact]
        public void One_plain_fact_per_line()
        {
            var text = ReportText.Build(Reports.WeakWifi());
            Assert.DoesNotContain("\t", text);
            Assert.DoesNotContain("  ", text);
            Assert.DoesNotContain("|", text);
            Assert.EndsWith("\r\n", text);
            Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
            foreach (var line in Lines(Reports.WeakWifi()).Skip(1)) Assert.Single(Regex.Matches(line, ": "));
        }

        [Fact]
        public void Does_not_depend_on_the_culture()
        {
            var r = Reports.Fixable() with { Downloads = new double?[] { 9.5, 1234.5 } };
            string expected = ReportText.Build(r);
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.Equal(expected, ReportText.Build(r));
                Assert.Contains("다운로드 속도 1: 9.5 Mbps", expected);
            }
            finally { CultureInfo.CurrentCulture = old; }
        }

        [Fact]
        public void Problem_names_are_fixed_words_and_unknown_details_are_left_out()
        {
            var r = Reports.Fixable() with
            {
                Problems = Enum.GetValues(typeof(ProblemId)).Cast<ProblemId>().Select(id => new Problem(id, false, false, id == ProblemId.Dns ? "evil.example" : "free text")).ToList(),
                SlowSite = "free text site",
            };
            var text = ReportText.Build(r);
            Assert.DoesNotContain("evil", text);
            Assert.DoesNotContain("free text", text);
            Assert.DoesNotContain("느린 사이트", text);
            Assert.Equal(Enum.GetValues(typeof(ProblemId)).Length, Lines(r).Count(l => l.StartsWith("찾은 문제: ")));
            Assert.DoesNotContain(Lines(r), l => l.Contains(Unknown) && l.StartsWith("찾은 문제"));

            var known = Reports.Fixable() with { SlowSite = "www.naver.com" };
            Assert.Contains("느린 사이트: www.naver.com", Lines(known));
        }

        [Fact]
        public void No_problems_says_none_only_for_a_healthy_fully_measured_report()
        {
            var healthy = Reports.Healthy();
            Assert.Equal((Overall.Healthy, false), (healthy.Overall, healthy.Segments.Values.Contains(SegmentStatus.Unknown)));
            Assert.Contains("찾은 문제: 없음", Lines(healthy));

            var unknown = Reports.Unknown();
            Assert.Empty(unknown.Problems);
            Assert.Contains(SegmentStatus.Unknown, unknown.Segments.Values);
            Assert.Contains("찾은 문제: 확인된 것 없음", Lines(unknown));
            Assert.DoesNotContain("찾은 문제: 없음", Lines(unknown));

        }

        [Fact]
        public void Every_site_failing_says_no_reply_not_unknown()
        {
            var m = Fakes.HealthyWired();
            var lines = Lines(Reports.Of(m with { Sites = SiteProbe.Hosts.Select(h => new SiteMeasure(h, null)).ToList() }));
            foreach (var host in SiteProbe.Hosts) Assert.Contains($"사이트 연결 시간 {host}: 응답 없음", lines);
        }

        [Fact]
        public void An_empty_site_list_still_lists_every_known_site_as_unknown()
        {
            var lines = Lines(Reports.Offline(true));
            foreach (var host in SiteProbe.Hosts) Assert.Contains($"사이트 연결 시간 {host}: " + Unknown, lines);
        }

        [Fact]
        public void Address_servers_without_a_measurement_are_listed_as_unknown()
        {
            var lines = Lines(Reports.Offline(true));
            foreach (var name in new[] { "Cloudflare", "Google", "KT" }) Assert.Contains(name + " DNS: " + Unknown, lines);
            var m = Fakes.HealthyWired();
            var partial = Lines(Reports.Of(m with { Dns = m.Dns with { Candidates = m.Dns.Candidates.Where(c => c.Key != "kt").ToList() } }));
            Assert.Contains("KT DNS: " + Unknown, partial);
            Assert.Contains("Google DNS: 12 ms, 응답 10/10", partial);
        }

        [Fact]
        public void A_change_since_the_scan_is_said_right_after_the_time()
        {
            var r = Reports.Fixable();
            var plain = Lines(r);
            var changed = ReportText.Build(r, true).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith("검사 시각:", changed[1]);
            Assert.Equal("이 검사 뒤에 설정을 바꿨어요. 아래 값은 바꾸기 전에 잰 값이에요.", changed[2]);
            Assert.Equal(plain, changed.Where((_, i) => i != 2));
            Assert.Equal(ReportText.Build(r), ReportText.Build(r, false));
        }

        [Fact]
        public void An_unreadable_wifi_signal_because_of_location_says_so()
        {
            var lines = Lines(Reports.WifiDenied());
            Assert.Contains("와이파이 신호: 확인할 수 없음(위치 권한 꺼짐)", lines);
            Assert.Contains("와이파이 대역: " + Unknown, lines);
            // 권한 때문이 아니면 그대로
            var m = Fakes.HealthyWifi();
            Assert.Contains("와이파이 신호: " + Unknown, Lines(Reports.Of(m with { Pc = m.Pc with { Wifi = new WifiInfo(null, null, false) } })));
        }

        [Fact]
        public void The_address_check_catches_short_ipv6_forms()
        {
            foreach (var text in new[] { "::1", "fe80::1", "2001:db8::53", "a:b:c" })
                Assert.ThrowsAny<Exception>(() => AssertNoAddressLikeText(text));
            AssertNoAddressLikeText("검사 시각: 2026-12-19 14:05\r\n항목: 값");
        }

        [Fact]
        public void Known_values_are_kept_while_every_other_string_is_a_marker()
        {
            var m = Fakes.HealthyWired();
            var original = Reports.Of(m with { Sites = SiteProbe.Hosts.Select(h => new SiteMeasure(h, 30)).ToList() }) with { SlowSite = "www.naver.com" };
            original = original with { Problems = new[] { new Problem(ProblemId.Dns, true, true, "cloudflare") } };
            int count = 0;
            var marked = (Report)Fill(original, typeof(Report), () => Marker + Interlocked.Increment(ref count), keepKnown: true)!;
            Assert.True(count >= 5, $"only {count} text fields were marked");
            var text = ReportText.Build(marked);
            Assert.DoesNotContain("MARKER", text, StringComparison.OrdinalIgnoreCase);
            AssertNoAddressLikeText(text);
            Assert.Contains("Cloudflare DNS: 12 ms", text);
            Assert.Contains("더 나은 후보 Cloudflare DNS", text);
            Assert.Contains("사이트 연결 시간 www.naver.com: 30 ms", text);
            Assert.Contains("느린 사이트: www.naver.com", text);
            Assert.Contains("TCP 자동 조정: normal", text);
        }

        [Fact]
        public void Never_contains_addresses_or_names()
        {
            const string guid = "{3F2504E0-4F89-11D3-9A0C-0305E82C3301}", gateway = "192.168.45.1", dns = "10.20.30.40", proxy = "203.0.113.77:8080", v6 = "2001:db8::53";
            var m = Fakes.HealthyWifi();
            var r = Reports.Of(m with
            {
                Pc = m.Pc with
                {
                    Adapter = m.Pc.Adapter! with { Id = guid, Description = "Contoso AX200 Wireless Adapter", Gateway = gateway, Dns = new DnsConfig(new[] { dns, "10.20.30.41" }, new[] { v6 }, true, true, false) },
                    Proxy = new ProxyInfo(true, proxy, false, false),
                    VpnActive = true,
                },
            });
            var text = ReportText.Build(r);
            foreach (var secret in new[] { guid, guid.Trim('{', '}'), gateway, dns, "10.20.30.41", proxy, "203.0.113.77", v6, "Contoso", "AX200", "Wireless Adapter", Environment.MachineName, Environment.UserName })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            AssertNoAddressLikeText(text);
        }

        /// <summary>글자 항목마다 알아볼 표식을 넣고, 어떤 표식도 주소 모양의 글도 나오지 않아야 한다. 나중에 항목이 늘어도 걸린다.</summary>
        [Theory]
        [MemberData(nameof(MarkedReports))]
        internal void No_text_field_of_the_report_reaches_the_text(string name, Report original)
        {
            int count = 0;
            var marked = (Report)Fill(original, typeof(Report), () => Marker + Interlocked.Increment(ref count))!;
            Assert.True(count >= 8, $"{name}: only {count} text fields were marked");
            var text = ReportText.Build(marked);
            Assert.DoesNotContain(Marker, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("MARKER", text, StringComparison.OrdinalIgnoreCase);
            AssertNoAddressLikeText(text);
        }

        public static IEnumerable<object[]> MarkedReports() => new[]
        {
            new object[] { "wired", Reports.Fixable() },
            new object[] { "wifi", Reports.WeakWifi() },
            new object[] { "proxy", Reports.DeadProxy() },
            new object[] { "offline", Reports.Offline(true) },
            new object[] { "managed", Reports.Managed() },
        };

        static void AssertNoAddressLikeText(string text)
        {
            Assert.DoesNotMatch(@"\b\d{1,3}(\.\d{1,3}){3}\b", text);
            Assert.DoesNotMatch(@"::|[0-9A-Fa-f]{1,4}(:[0-9A-Fa-f]{0,4}){2,}", text);
            Assert.DoesNotMatch(@"[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}", text);
            Assert.DoesNotMatch(@"([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}", text);
        }

        /// <summary>같은 모양의 값을 새로 만들되 모든 글자(비어 있는 것도)를 표식으로 바꾼다. 문자열 목록은 하나 이상 채운다.</summary>
        static object? Fill(object? value, Type declared, Func<string> marker, bool keepKnown = false)
        {
            if (declared == typeof(string)) return keepKnown && value is string known && Known.Contains(known) ? known : marker();
            if (value == null) return null;
            var type = value.GetType();
            if (type.IsValueType || value is IDictionary) return value;
            if (value is IEnumerable items)
            {
                var element = declared.GetGenericArguments()[0];
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
                foreach (var item in items) list.Add(Fill(item, element, marker, keepKnown));
                if (element == typeof(string) && list.Count == 0) list.Add(marker());
                return list;
            }
            var ctor = type.GetConstructors().Single();
            var args = ctor.GetParameters().Select(p => Fill(type.GetProperty(p.Name!)!.GetValue(value), p.ParameterType, marker, keepKnown)).ToArray();
            return ctor.Invoke(args);
        }
    }
}
