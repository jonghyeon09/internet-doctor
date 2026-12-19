using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Model;

namespace InternetDoctor.Judging
{
    /// <summary>측정값에서 문제 9가지를 찾는다. 반환 순서는 ProblemId 순서다.</summary>
    internal static class ProblemJudge
    {
        public static IReadOnlyList<Problem> Judge(Measurements m, SegmentResult s)
        {
            var list = new List<Problem?>
            {
                DnsProblem(m),
                ProxyProblem(m),
                AutoTuningProblem(m),
                SharingProblem(m),
                Guide(ProblemId.AppUsage, Conditions.AppUsageHigh(m)),
                Guide(ProblemId.Vpn, VpnSlow(m)),
                Guide(ProblemId.Wifi, Conditions.WifiWeak(m, s.Status[Segment.PcRouter] == SegmentStatus.Slow)),
                Guide(ProblemId.Cable, CableSlow(m)),
                Guide(ProblemId.SlowSegment, AnySlowFrontSegment(s.Status)),
            };
            return list.Where(p => p != null).Select(p => p!).ToList();
        }

        /// <summary>지금 DNS 서버가 질문의 절반 이상에 답하지 않는다. 질문이 없었으면 죽었다고 보지 않는다.</summary>
        public static bool DnsDead(Measurements m) => IsDead(m.Dns.Current);

        public static bool AnySlowFrontSegment(IReadOnlyDictionary<Segment, SegmentStatus> status) =>
            status[Segment.PcRouter] == SegmentStatus.Slow || status[Segment.RouterIsp] == SegmentStatus.Slow;

        static Problem? Guide(ProblemId id, bool present) => present ? new Problem(id, false, false, null) : null;

        internal static bool IsDead(DnsServerResult r) =>
            r.Asked > 0 && (double)r.Answered / r.Asked <= 1 - Thresholds.DnsDeadRatio;

        internal static bool Usable(DnsServerResult r) =>
            r.Asked > 0 && r.MedianMs != null && (double)r.Answered / r.Asked > Thresholds.DnsDeadRatio;

        static Problem? DnsProblem(Measurements m)
        {
            var cur = m.Dns.Current;
            if (cur.Asked <= 0) return null;
            var best = m.Dns.Candidates.Where(Usable).OrderBy(c => c.MedianMs!.Value).FirstOrDefault();
            if (best == null) return null;

            bool dead = IsDead(cur);
            // VPN이나 암호화 DNS에서는 일반 UDP 질문이 막힐 수 있어 무응답이 DNS가 죽었다는 증거가 아니다.
            if (dead && (m.Pc.VpnActive || m.Pc.Adapter?.Dns.Encrypted == true)) return null;
            bool slow = !dead && cur.MedianMs is double now && now > Thresholds.DnsMs
                && best.MedianMs!.Value <= now * Thresholds.DnsRatio
                && now - best.MedianMs.Value >= Thresholds.DnsGainMs;
            if (!dead && !slow) return null;

            var pc = m.Pc;
            var dns = pc.Adapter?.Dns;
            bool manual = dns != null && (dns.V4Manual || dns.V6Manual);
            bool guideOnly = pc.Adapter == null || pc.IsManaged || pc.VpnActive || dns!.Encrypted || dns.PerProfile || (manual && !dead);
            if (guideOnly) return new Problem(ProblemId.Dns, false, false, best.Key);
            bool unchecked_ = pc.IsLaptop || manual;
            return new Problem(ProblemId.Dns, true, !unchecked_, best.Key);
        }

        static Problem? ProxyProblem(Measurements m)
        {
            var p = m.Pc.Proxy;
            if (p == null || !p.Enabled || p.Reachable != false) return null;
            bool fix = !m.Pc.IsManaged && !p.ByPolicy;
            return new Problem(ProblemId.Proxy, fix, fix, null);
        }

        static Problem? AutoTuningProblem(Measurements m)
        {
            if (!Conditions.AutoTuningRestricted(m)) return null;
            bool fix = !m.Pc.IsManaged && !m.Pc.AutoTuning.ByPolicy;
            return new Problem(ProblemId.AutoTuning, fix, fix, null);
        }

        static Problem? SharingProblem(Measurements m)
        {
            if (!Conditions.UpdateUploading(m)) return null;
            var sh = m.Pc.Sharing;
            // 모드 1~3만 되돌릴 수 있다. 다른 모드는 끄면 원래대로 못 돌린다.
            bool fix = !m.Pc.IsManaged && !sh.ByPolicy && sh.Mode is int mode && mode >= 1 && mode <= 3;
            return new Problem(ProblemId.UpdateSharing, fix, fix, null);
        }

        static bool VpnSlow(Measurements m)
        {
            if (!Conditions.VpnActive(m)) return false;
            bool downloadLow = m.DownloadMbps is double d && d < Thresholds.MinDownloadMbps;
            var sites = m.Sites ?? new List<SiteMeasure>();
            // 사이트가 전부 실패하면 VPN 때문인지 연결 자체가 안 되는지 알 수 없으므로 근거로 쓰지 않는다.
            bool allFailed = sites.All(x => x.ConnectMs == null);
            int slowSites = allFailed ? 0 : sites.Count(x => x.ConnectMs == null || x.ConnectMs > Thresholds.SiteMs);
            return downloadLow || slowSites >= Thresholds.SlowSiteCount;
        }

        static bool CableSlow(Measurements m)
        {
            var a = m.Pc.Adapter;
            // LinkMbps 0은 연결 속도를 읽지 못한 값이므로 낮다고 보지 않는다.
            return a != null && !a.IsWifi && a.SupportsGigabit && a.LinkMbps > 0 && a.LinkMbps <= Thresholds.CableMbps;
        }
    }
}
