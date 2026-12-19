using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using T = InternetDoctor.Ui.Copy.Details;

namespace InternetDoctor.Ui
{
    /// <summary>
    /// "결과 복사"와 마지막 결과 파일에 들어가는 글. 친구나 통신사에게 붙여 넣으므로 전문 용어를 써도 된다.
    /// 한 줄에 사실 하나, 표와 탭과 칸 맞춤 없이 채팅 앱에서도 그대로 읽힌다.
    /// 허용한 항목만 하나씩 적는다(주소, 장치와 와이파이 이름, PC와 사용자 이름, 앱과 VPN 이름은 값이 아예 여기로 오지 않는다).
    /// 정해진 낱말이 아닌 글자(문제의 Detail, SlowSite, 사이트 이름, 설정 단계 이름)는 알려진 것만 적고 모르면 뺀다.
    /// </summary>
    internal static class ReportText
    {
        const string Separator = "\r\n";
        static readonly string[] Levels = { "disabled", "highlyrestricted", "restricted", "normal", "experimental" };
        static readonly string[] DnsKeys = { "cloudflare", "google", "kt" };

        public static string Build(Report r) => Build(r, false);

        /// <param name="settingsChanged">검사 뒤에 설정을 바꿨을 수 있으면 true. 아래 값이 바꾸기 전의 것이라고 한 줄 알린다.</param>
        public static string Build(Report r, bool settingsChanged)
        {
            var lines = new List<string> { Copy.Headline(r) };
            lines.AddRange(Scan(r));
            if (settingsChanged) lines.Insert(2, Names.SettingsChanged);
            lines.AddRange(Segments(r));
            lines.AddRange(Dns(r.Data.Dns));
            if (r.Data.NamesResolve is bool names) lines.Add(Line(T.NamesResolve, T.Works(names)));
            lines.AddRange(Sites(r));
            lines.AddRange(Settings(r.Data.Pc));
            if (r.Data.WebWorks is bool web) lines.Add(Line(T.WebWorks, T.Works(web)));
            lines.AddRange(Problems(r));
            return string.Join(Separator, lines) + Separator;
        }

        static string Line(string name, string value) => name + ": " + value;

        static IEnumerable<string> Scan(Report r)
        {
            var pc = r.Data.Pc;
            var adapter = pc.Adapter;
            yield return Line(T.TakenAt, r.TakenAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            yield return Line(T.Connection, adapter == null ? T.Unknown : adapter.IsWifi ? T.Wifi : T.Wired);
            yield return Line(T.Link, T.Mbps(adapter?.LinkMbps > 0 ? adapter.LinkMbps : (double?)null));
            if (adapter?.IsWifi == true)
            {
                yield return Line(T.Signal, pc.Wifi?.AccessDenied == true ? T.Unknown + Names.NoLocation : T.Percent(pc.Wifi?.SignalPercent));
                yield return Line(T.Band, T.Band24(pc.Wifi?.Is24GHz));
            }
            if (r.Downloads.Count > 1)
                for (int i = 0; i < r.Downloads.Count; i++) yield return Line($"{T.Download} {i + 1}", T.Mbps(r.Downloads[i]));
            else yield return Line(T.Download, T.Mbps(r.Data.DownloadMbps));
        }

        static IEnumerable<string> Segments(Report r)
        {
            var path = r.Data.Path;
            var stats = new[] { (Segment.PcRouter, (PingStats?)path.Gateway), (Segment.RouterIsp, path.IspHop), (Segment.IspSite, path.Anchor) };
            foreach (var (segment, ping) in stats)
            {
                string name = Copy.SegmentName(segment);
                yield return Line(name, Copy.StatusWord(r.Segments.TryGetValue(segment, out var status) ? status : SegmentStatus.Unknown));
                yield return Line(name + " 응답", T.Ping(ping));
            }
        }

        static IEnumerable<string> Dns(DnsMeasure dns)
        {
            yield return Line(Names.CurrentDns, T.Dns(dns.Current));
            foreach (var key in DnsKeys)
            {
                var candidate = dns.Candidates.FirstOrDefault(c => c.Key == key);
                yield return Line(T.DnsName(key), candidate == null ? T.Unknown : T.Dns(candidate));
            }
        }

        static IEnumerable<string> Sites(Report r)
        {
            var sites = r.Data.Sites;
            // 연결 시간이 없는 항목은 재 보았지만 붙지 않은 것이다. 목록이 비어 있으면 재지 못한 것이다.
            for (int i = 0; i < sites.Count; i++)
                yield return Line($"{T.GroupSites} {SiteName(sites[i].Host, i)}", sites[i].ConnectMs == null ? T.NoReply : T.Ms(sites[i].ConnectMs));
            if (sites.Count == 0)
                foreach (var host in SiteHosts) yield return Line($"{T.GroupSites} {host}", T.Unknown);
            if (r.SlowSite != null && SiteHosts.Contains(r.SlowSite)) yield return Line(Names.SlowSite, r.SlowSite);
        }

        static IEnumerable<string> Settings(PcState pc)
        {
            yield return Line(T.Vpn, pc.VpnActive ? T.On : T.Off);
            yield return Line(T.Proxy, T.ProxyState(pc.Proxy));
            yield return Line(T.AutoTuning, Levels.Contains(pc.AutoTuning.Level) ? pc.AutoTuning.Level : T.Unknown);
            yield return Line(T.Sharing, T.Mbps(pc.Sharing.UploadMbps));
            yield return Line(T.Usage, T.Mbps(pc.UsageMbps));
        }

        static IEnumerable<string> Problems(Report r)
        {
            if (r.Problems.Count == 0) yield return Line(Names.Found, IsFullyChecked(r) ? Names.None : Names.NoneConfirmed);
            foreach (var p in r.Problems)
            {
                string text = Names.Problem(p.Id);
                if (p.Id == ProblemId.Dns && p.Detail != null && DnsKeys.Contains(p.Detail)) text += ", 더 나은 후보 " + T.DnsName(p.Detail);
                yield return Line(Names.Found, text);
            }
        }

        /// <summary>문제가 없다고 말해도 되는 것은 정상이고 모든 구간을 확인했을 때뿐이다.</summary>
        static bool IsFullyChecked(Report r) => r.Overall == Overall.Healthy
            && new[] { Segment.PcRouter, Segment.RouterIsp, Segment.IspSite }.All(s => r.Segments.TryGetValue(s, out var status) && status != SegmentStatus.Unknown);

        static IReadOnlyList<string> SiteHosts => SiteProbe.Hosts;

        /// <summary>목록에 있는 사이트만 이름을 적는다. 그 밖의 것은 번호만 적는다.</summary>
        static string SiteName(string host, int index) => SiteHosts.Contains(host) ? host : (index + 1).ToString(CultureInfo.InvariantCulture);

        static class Names
        {
            public const string CurrentDns = "현재 DNS", SlowSite = "느린 사이트", Found = "찾은 문제", None = "없음", NoneConfirmed = "확인된 것 없음",
                NoLocation = "(위치 권한 꺼짐)", SettingsChanged = "이 검사 뒤에 설정을 바꿨어요. 아래 값은 바꾸기 전에 잰 값이에요.";

            public static string Problem(ProblemId id) => id switch
            {
                ProblemId.Dns => "주소 찾기(DNS)가 느리거나 답이 없음",
                ProblemId.Proxy => "프록시 설정",
                ProblemId.AutoTuning => "TCP 자동 조정이 제한됨",
                ProblemId.UpdateSharing => "윈도우 업데이트 공유 업로드",
                ProblemId.AppUsage => "다른 프로그램이 인터넷을 많이 쓰고 있음",
                ProblemId.Vpn => "VPN 사용 중",
                ProblemId.Wifi => "와이파이 신호나 대역",
                ProblemId.Cable => "랜선이나 연결 속도",
                ProblemId.SlowSegment => "느린 구간",
                _ => T.Unknown,
            };
        }
    }
}
