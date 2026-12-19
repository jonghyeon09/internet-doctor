using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>고친 항목만 다시 재서 검사 때와 비교한다. 예외는 나가지 않고, 재지 못하거나 취소되면 ChangedUnmeasured다.</summary>
    internal static class Remeasure
    {
        public static Task<FixResult> DnsAsync(Report report, RestoreDns applied, IProbes probes, CancellationToken ct)
        {
            var old = report.Data.Dns.Current;
            return CompareAsync(ProblemId.Dns, Text(old.MedianMs, "ms"), async () =>
            {
                var pc = await probes.ReadPcAsync(ct).ConfigureAwait(false);
                // 그사이 다른 어댑터를 쓰게 됐거나 아직 예전 서버로 보이면 새 서버를 잰 것이 아니다
                if (!string.Equals(pc.Adapter?.Id, applied.AdapterId, StringComparison.OrdinalIgnoreCase) || !applied.IsV4StateOf(pc.Adapter!.Dns))
                    return (Outcome.ChangedUnmeasured, null, false);
                var now = (await probes.MeasureDnsAsync(pc, ct).ConfigureAwait(false)).Current;
                return (OutcomeJudge.Dns(old, now), Text(now.MedianMs, "ms"), ProblemJudge.IsDead(now));
            }, ct);
        }

        /// <summary>검사 때 두 번 재지 못했으면 비교할 수 없으므로 데이터를 쓰지 않는다.</summary>
        public static Task<FixResult> DownloadAsync(Report report, IProbes probes, CancellationToken ct)
        {
            double? old = OutcomeJudge.Average(report.Downloads);
            return CompareAsync(ProblemId.AutoTuning, Text(old, "Mbps"), async () =>
            {
                if (old == null) return (Outcome.ChangedUnmeasured, null, false);
                var first = await probes.MeasureDownloadAsync(ct).ConfigureAwait(false);
                var now = new[] { first, await probes.MeasureDownloadAsync(ct).ConfigureAwait(false) };
                return (OutcomeJudge.Download(report.Downloads, now), Text(OutcomeJudge.Average(now), "Mbps"), false);
            }, ct);
        }

        static async Task<FixResult> CompareAsync(ProblemId id, string? before, Func<Task<(Outcome, string?, bool)>> measure, CancellationToken ct)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var (outcome, after, isDead) = await measure().ConfigureAwait(false);
                return new FixResult(id, outcome, before, after, isDead);
            }
            catch (Exception) { return new FixResult(id, Outcome.ChangedUnmeasured, before, null); }
        }

        static string? Text(double? value, string unit) =>
            value is double v ? v.ToString(v < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + unit : null;
    }
}
