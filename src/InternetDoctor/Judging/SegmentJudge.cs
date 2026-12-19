using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Model;

namespace InternetDoctor.Judging
{
    internal sealed record SegmentResult(IReadOnlyDictionary<Segment, SegmentStatus> Status, string? SlowSite, bool DownloadWasReason);

    internal static class SegmentJudge
    {
        public static SegmentResult Judge(Measurements m)
        {
            // 어댑터나 게이트웨이를 찾지 못했어도 인터넷이 되면 끊긴 것이 아니다. 게이트웨이가 답하지 않는 것처럼 본다.
            if (string.IsNullOrEmpty(m.Pc.Adapter?.Gateway))
                m = m with { Path = m.Path with { Gateway = new PingStats(0, 0, null) } };
            var path = m.Path;
            bool gatewayReplies = path.Gateway.Received > 0;

            if (!path.Online)
            {
                return gatewayReplies
                    ? Result(JudgePcRouter(m), SegmentStatus.Broken, SegmentStatus.Unknown)
                    : Result(SegmentStatus.Broken, SegmentStatus.Unknown, SegmentStatus.Unknown);
            }

            var pc = gatewayReplies ? JudgePcRouter(m) : SegmentStatus.Unknown;
            bool downloadReason;
            var isp = JudgeRouterIsp(m, pc, out downloadReason);
            var (site, slowSite) = JudgeIspSite(m, pc, isp);
            if (m.Path.HopsAmbiguous || m.Pc.VpnActive)
            {
                if (site == SegmentStatus.Slow) site = SegmentStatus.Unknown;
            }
            return Result(pc, isp, site, slowSite, downloadReason);
        }

        static SegmentResult Result(SegmentStatus pc, SegmentStatus isp, SegmentStatus site, string? slowSite = null, bool downloadReason = false) =>
            new SegmentResult(new Dictionary<Segment, SegmentStatus>
            {
                [Segment.PcRouter] = pc,
                [Segment.RouterIsp] = isp,
                [Segment.IspSite] = site,
            }, slowSite, downloadReason);

        static SegmentStatus JudgePcRouter(Measurements m)
        {
            var gw = m.Path.Gateway;
            if (gw.MedianMs is double ms && ms > GatewayLimit(m) && !IsFast(m, m.Path.IspHop) && !IsFast(m, m.Path.Anchor)) return SegmentStatus.Slow;
            if (LossConfirmed(gw, m.Path.IspHop, m.Path.Anchor)) return SegmentStatus.Slow;
            return SegmentStatus.Normal;
        }

        static double GatewayLimit(Measurements m) => m.Pc.Adapter?.IsWifi == true ? Thresholds.GatewayWifiMs : Thresholds.GatewayWiredMs;

        /// <summary>공유기보다 먼 곳(통신사 장비, 바깥 서버)의 응답이 제 기준 안인지. 장비는 측정 응답만 늦게 하면서 데이터는 빨리 넘겨주는 일이 흔해서,
        /// 더 먼 곳이 빠르면 그 앞 장비의 지연은 느리다는 증거가 아니다.</summary>
        static bool IsFast(Measurements m, PingStats? farther) => farther?.MedianMs <= GatewayLimit(m) + Thresholds.IspExtraMs;

        static SegmentStatus JudgeRouterIsp(Measurements m, SegmentStatus pc, out bool downloadReason)
        {
            downloadReason = false;
            var path = m.Path;
            var hop = path.IspHop;
            bool hopReplies = hop != null && hop.Received > 0;
            double? download = m.DownloadMbps;

            // 지연: 둘 다 중앙값이 있을 때만 게이트웨이와의 차이로 본다.
            bool latencySlow = hopReplies && path.Gateway.MedianMs is double g && hop!.MedianMs is double h
                && h - g > Thresholds.IspExtraMs && !IsFast(m, path.Anchor);
            // 손실: 뒤쪽(Anchor)에서도 보여야 한다. PC-공유기가 느리면 이 근거로는 Slow로 만들지 않는다.
            bool lossSlow = hopReplies && LossConfirmed(hop!, path.Anchor);

            bool downloadEligible = (m.Pc.Adapter?.LinkMbps ?? 0) >= Thresholds.EnoughLinkMbps
                && pc == SegmentStatus.Normal
                && !Conditions.AnyOtherCause(m, pc == SegmentStatus.Slow)
                && !Conditions.CauseUnreadable(m);
            bool downloadLow = download is double d && d < Thresholds.MinDownloadMbps;
            bool downloadSlow = downloadLow && downloadEligible;

            SegmentStatus status;
            if (latencySlow) status = SegmentStatus.Slow;
            else if ((lossSlow || downloadSlow) && pc != SegmentStatus.Slow)
            {
                status = SegmentStatus.Slow;
                downloadReason = !lossSlow;
            }
            else if (lossSlow) status = SegmentStatus.Unknown;
            else if (downloadLow) status = SegmentStatus.Unknown;
            else if (hopReplies) status = SegmentStatus.Normal;
            else status = download.HasValue ? SegmentStatus.Normal : SegmentStatus.Unknown;

            if (status == SegmentStatus.Slow && (path.HopsAmbiguous || m.Pc.VpnActive))
            {
                status = SegmentStatus.Unknown;
                downloadReason = false;
            }
            return status;
        }

        static (SegmentStatus, string?) JudgeIspSite(Measurements m, SegmentStatus pc, SegmentStatus isp)
        {
            var sites = m.Sites ?? new List<SiteMeasure>();
            if (sites.Count == 0 || sites.All(s => s.ConnectMs == null)) return (SegmentStatus.Unknown, null);

            bool frontSlow = pc == SegmentStatus.Slow || isp == SegmentStatus.Slow;
            // 모호함/VPN 때문에 Unknown으로 바뀐 RouterIsp는 앞 구간이 느린 것으로 보지 않으므로 중앙값을 빼지 않는다.
            double hopMs = frontSlow ? m.Path.IspHop?.MedianMs ?? 0 : 0;
            var before = sites.Where(s => s.ConnectMs == null || s.ConnectMs > Thresholds.SiteMs).ToList();
            var after = sites.Where(s => s.ConnectMs == null || s.ConnectMs - hopMs > Thresholds.SiteMs).ToList();

            if (!frontSlow || before.Count < Thresholds.SlowSiteCount)
                return Count(before);
            if (after.Count >= Thresholds.SlowSiteCount) return (SegmentStatus.Slow, null);
            return (SegmentStatus.Unknown, null);
        }

        static (SegmentStatus, string?) Count(List<SiteMeasure> slow)
        {
            if (slow.Count >= Thresholds.SlowSiteCount) return (SegmentStatus.Slow, null);
            return (SegmentStatus.Normal, slow.Count == 1 ? slow[0].Host : null);
        }

        static double LossRate(PingStats s) => s.Sent > 0 ? (double)s.Lost / s.Sent : 0;

        /// <summary>손실이 뒤쪽 측정에서도 보일 때만 인정한다. 뒤쪽이 전부 무응답이면 근거가 아니다.</summary>
        static bool LossConfirmed(PingStats s, params PingStats?[] later)
        {
            if (s.Received <= 0 || s.Lost < Thresholds.LossCount) return false;
            return later.Any(l => l != null && l.Received > 0 && l.Lost >= Thresholds.LossCount
                && LossRate(l) >= LossRate(s) / 2);
        }
    }
}
