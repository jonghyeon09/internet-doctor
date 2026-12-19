using System;
using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Model;

namespace InternetDoctor.Judging
{
    internal static class ReportJudge
    {
        public static Report Build(Measurements m, DateTime at)
        {
            var seg = SegmentJudge.Judge(m);
            var problems = ProblemJudge.Judge(m, seg);
            var downloads = m.DownloadMbps.HasValue ? new List<double?> { m.DownloadMbps } : new List<double?>();
            return new Report(Decide(seg.Status, problems, m), seg.Status, problems, seg.SlowSite, m, downloads, at);
        }

        /// <param name="downloadRemeasured">두 번째 검사가 다운로드를 다시 쟀을 때만 true. 아니면 두 번째 값을 잇지 않는다.</param>
        public static Report Confirm(Report first, Report second, bool downloadRemeasured)
        {
            var segments = new Dictionary<Segment, SegmentStatus>();
            foreach (Segment s in Enum.GetValues(typeof(Segment)))
            {
                var a = first.Segments[s];
                var b = second.Segments[s];
                // 두 번 모두 느릴 때만 느림. 두 번째만 느리면 확정할 수 없다.
                // 첫 검사가 정상이었을 때만 정상. 알 수 없음이나 끊김이었으면 판단할 수 없으므로 알 수 없음.
                segments[s] = b == SegmentStatus.Slow && a != SegmentStatus.Slow
                    ? (a == SegmentStatus.Normal ? SegmentStatus.Normal : SegmentStatus.Unknown)
                    : b;
            }

            var seenFirst = new HashSet<ProblemId>(first.Problems.Select(p => p.Id));
            var problems = second.Problems
                .Where(p => seenFirst.Contains(p.Id))
                .Where(p => p.Id != ProblemId.SlowSegment || ProblemJudge.AnySlowFrontSegment(segments))
                .OrderBy(p => p.Id)
                .ToList();

            string? slowSite = first.SlowSite != null && first.SlowSite == second.SlowSite ? second.SlowSite : null;
            var downloads = downloadRemeasured ? first.Downloads.Concat(second.Downloads).ToList() : first.Downloads.ToList();
            return new Report(Decide(segments, problems, second.Data), segments, problems, slowSite, second.Data, downloads, second.TakenAt);
        }

        /// <summary>끊긴 것이 아니라 PC 설정(응답 없는 DNS, 응답 없는 프록시) 때문에 인터넷이 안 되는 상태인가.</summary>
        public static bool BlockedByPcSettings(Report r) => BlockedByPcSettings(r.Problems, r.Data);

        static bool BlockedByPcSettings(IReadOnlyList<Problem> problems, Measurements data) =>
            problems.Any(p => p.Id == ProblemId.Proxy)
            || (problems.Any(p => p.Id == ProblemId.Dns) && ProblemJudge.DnsDead(data));

        static Overall Decide(IReadOnlyDictionary<Segment, SegmentStatus> seg, IReadOnlyList<Problem> problems, Measurements data)
        {
            if (seg.Values.Any(v => v == SegmentStatus.Broken) || BlockedByPcSettings(problems, data)) return Overall.Offline;
            if (problems.Count > 0 || seg.Values.Any(v => v == SegmentStatus.Slow)) return Overall.Problems;
            return Overall.Healthy;
        }
    }
}
