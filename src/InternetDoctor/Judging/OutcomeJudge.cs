using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Model;

namespace InternetDoctor.Judging
{
    internal enum Outcome { Improved, NoChange, ChangedUnmeasured, Failed, RolledBack }

    /// <summary>고치기 전과 후의 측정값을 비교한다. 비교할 값이 없으면 ChangedUnmeasured다.</summary>
    internal static class OutcomeJudge
    {
        /// <summary>응답하지 않던 것이 응답하거나, 중앙값이 30% 이상이면서 20ms 이상 줄면 Improved.</summary>
        public static Outcome Dns(DnsServerResult before, DnsServerResult after)
        {
            if (before.Asked <= 0 || after.Asked <= 0) return Outcome.ChangedUnmeasured;
            if (!ProblemJudge.Usable(after)) return Outcome.NoChange;
            if (ProblemJudge.IsDead(before)) return Outcome.Improved;
            if (before.MedianMs is not double old) return Outcome.ChangedUnmeasured;
            double gain = old - after.MedianMs!.Value;
            return gain >= old * Thresholds.DnsImprovedRatio && gain >= Thresholds.DnsImprovedMs ? Outcome.Improved : Outcome.NoChange;
        }

        /// <summary>전후 각 2회의 평균이 20% 이상 빨라지면 Improved.</summary>
        public static Outcome Download(IReadOnlyList<double?> before, IReadOnlyList<double?> after)
        {
            if (Average(before) is not double old || Average(after) is not double now) return Outcome.ChangedUnmeasured;
            return now > old && now >= old * (1 + Thresholds.DownloadImprovedRatio) ? Outcome.Improved : Outcome.NoChange;
        }

        /// <summary>두 번 모두 쟀을 때만 평균을 낸다.</summary>
        public static double? Average(IReadOnlyList<double?> downloads) =>
            downloads.Count == 2 && downloads.All(d => d.HasValue) ? downloads.Average() : null;
    }
}
