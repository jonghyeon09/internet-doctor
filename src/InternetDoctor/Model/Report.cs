using System;
using System.Collections.Generic;

namespace InternetDoctor.Model
{
    internal enum Segment { PcRouter, RouterIsp, IspSite }
    internal enum SegmentStatus { Normal, Slow, Unknown, Broken }
    internal enum ProblemId { Dns, Proxy, AutoTuning, UpdateSharing, AppUsage, Vpn, Wifi, Cable, SlowSegment }
    internal enum Overall { Healthy, Problems, Offline }

    /// <summary>Dns의 Detail은 후보 Key.</summary>
    internal sealed record Problem(ProblemId Id, bool CanFix, bool CheckedByDefault, string? Detail);

    /// <summary>Downloads: 검사 중 잰 다운로드 1~2회.</summary>
    internal sealed record Report(
        Overall Overall,
        IReadOnlyDictionary<Segment, SegmentStatus> Segments,
        IReadOnlyList<Problem> Problems,
        string? SlowSite,
        Measurements Data,
        IReadOnlyList<double?> Downloads,
        DateTime TakenAt);
}
