using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Scanning
{
    internal enum ScanStage { Pc, Path, Dns, Sites, Download, Recheck }

    /// <summary>측정을 순서대로 하나씩 하고, 문제가 있으면 관련된 것만 다시 재서 확정한다.</summary>
    internal sealed class ScanRunner
    {
        const int MaxDownloads = 2;
        static readonly ScanStage[] Order = { ScanStage.Pc, ScanStage.Path, ScanStage.Dns, ScanStage.Sites, ScanStage.Download };

        readonly IProbes probes;
        readonly Func<DateTime> now;

        public ScanRunner(IProbes probes, Func<DateTime> now)
        {
            this.probes = probes;
            this.now = now;
        }

        /// <summary>한 번의 검사에서 쌓이는 측정값과 다운로드 상태.</summary>
        sealed class State
        {
            public PcState Pc = FailedPc;
            public PathMeasure Path = FailedPath;
            public DnsMeasure Dns = FailedDns;
            public IReadOnlyList<SiteMeasure> Sites = new List<SiteMeasure>();
            public double? Download;
            public bool? NamesResolve, WebWorks;
            public int DownloadsRun;
            public bool DownloadSkipped;   // 오프라인이거나 종량제를 거절해서 첫 다운로드를 건너뜀
            public bool MeteredAsked;

            /// <summary>경로 확인이 실패했거나 안 된다고 나왔어도 사이트에 연결됐다면 인터넷은 되는 것이다.</summary>
            public Measurements ToMeasurements()
            {
                var path = Path with { Online = Path.Online || Sites.Any(s => s.ConnectMs != null) };
                return new Measurements(Pc, path, Dns, Download, Sites, NamesResolve, WebWorks);
            }
        }

        static readonly PingStats NoReply = new PingStats(0, 0, null);
        static readonly PathMeasure FailedPath = new PathMeasure(NoReply, null, false, NoReply, false);
        static readonly DnsMeasure FailedDns = new DnsMeasure(new DnsServerResult("current", 0, 0, null), new List<DnsServerResult>());
        // 읽지 못한 설정은 아무것도 탓하지 않고 아무것도 고치지 못하게 하는 쪽으로 둔다.
        static readonly PcState FailedPc = new PcState(
            Adapter: null, IsLaptop: true, IsManaged: true, IsMetered: true, VpnActive: false,
            Proxy: new ProxyInfo(false, "", null, true),
            AutoTuning: new AutoTuningInfo("unknown", true),
            Sharing: new UpdateSharing(null, null, true),
            UsageMbps: null, Wifi: null);

        // 호출한 쪽의 SynchronizationContext로 돌아와야 하므로(종량제 질문이 대화상자를 띄운다) RunAsync 흐름에는 ConfigureAwait(false)를 쓰지 않는다.
        public async Task<Report> RunAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage>? progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var s = new State();
            foreach (var stage in Order)
                await MeasureAsync(s, stage, confirmMeteredDownload, progress, ct);

            ct.ThrowIfCancellationRequested();
            var first = await JudgeAsync(s, progress, ct);
            var todo = Plan(first, s);
            if (todo.Count == 0) return first;

            if (ReportJudge.NeedsProof(first) == (false, false)) progress?.Report(ScanStage.Recheck); // 아니면 JudgeAsync가 이미 알렸다
            int downloadsBefore = s.DownloadsRun;
            // 다시 잰 측정이 실패하면 첫 값을 되살리지 않고 대체값을 쓴다. 한 번만 잰 문제를 확정해 버리기 때문이다.
            foreach (var stage in Order)
            {
                // 다시 잰 경로가 안 되면, 아까 연결된 사이트를 지금도 된다는 증거로 쓰지 않고 새로 잰다
                bool isStale = stage == ScanStage.Sites && todo.Contains(ScanStage.Path) && !s.Path.Online;
                if (todo.Contains(stage) || isStale) await MeasureAsync(s, stage, confirmMeteredDownload, null, ct);
            }

            ct.ThrowIfCancellationRequested();
            var second = await JudgeAsync(s, null, ct);
            return ReportJudge.Confirm(first, second, s.DownloadsRun > downloadsBefore);
        }

        /// <summary>판정한다. 죽은 DNS 서버나 프록시가 있으면 그래도 인터넷이 되는지 확인해 다시 판정한다.</summary>
        async Task<Report> JudgeAsync(State s, IProgress<ScanStage>? progress, CancellationToken ct)
        {
            s.NamesResolve = s.WebWorks = null;
            var report = ReportJudge.Build(s.ToMeasurements(), now());
            var (names, web) = ReportJudge.NeedsProof(report);
            if (!names && !web) return report;
            progress?.Report(ScanStage.Recheck);
            if (names) s.NamesResolve = await Guard(() => probes.NamesResolveAsync(ct), null, ct);
            if (web) s.WebWorks = await Guard(() => probes.WebWorksAsync(ct), null, ct);
            return ReportJudge.Build(s.ToMeasurements(), now());
        }

        async Task MeasureAsync(State s, ScanStage stage, Func<Task<bool>> confirm, IProgress<ScanStage>? progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (stage == ScanStage.Download)
            {
                await DownloadAsync(s, confirm, progress, ct);
                return;
            }

            progress?.Report(stage);
            switch (stage)
            {
                case ScanStage.Pc:
                    s.Pc = await Guard(() => probes.ReadPcAsync(ct), FailedPc, ct);
                    break;
                case ScanStage.Path:
                    s.Path = await Guard(() => probes.MeasurePathAsync(s.Pc, ct), FailedPath, ct);
                    break;
                case ScanStage.Dns:
                    s.Dns = await Guard(() => probes.MeasureDnsAsync(s.Pc, ct), FailedDns, ct);
                    break;
                case ScanStage.Sites:
                    s.Sites = await Guard(() => probes.MeasureSitesAsync(ct), new List<SiteMeasure>(), ct) ?? new List<SiteMeasure>();
                    break;
            }
        }

        async Task DownloadAsync(State s, Func<Task<bool>> confirm, IProgress<ScanStage>? progress, CancellationToken ct)
        {
            bool recheck = s.DownloadsRun > 0 || s.DownloadSkipped;
            if (recheck && (s.DownloadSkipped || s.DownloadsRun >= MaxDownloads)) return;
            // 사이트는 이미 쟀으므로 경로 확인이 실패했어도 사이트가 연결되면 온라인으로 본다. 오프라인이면 첫 다운로드는 건너뛴 것으로 굳어진다.
            if (!s.ToMeasurements().Path.Online)
            {
                if (!recheck) s.DownloadSkipped = true;
                return;
            }
            if (s.Pc.IsMetered && !s.MeteredAsked)
            {
                s.MeteredAsked = true;
                if (!await AskAsync(confirm, ct))
                {
                    s.DownloadSkipped = true;
                    return;
                }
            }

            progress?.Report(ScanStage.Download);
            s.Download = await Guard(() => probes.MeasureDownloadAsync(ct), null, ct);
            s.DownloadsRun++;
        }

        /// <summary>대화상자가 닫히기를 기다리는 중에도 취소가 바로 먹는다. 질문이 실패하면 거절로 본다.</summary>
        static async Task<bool> AskAsync(Func<Task<bool>> confirm, CancellationToken ct)
        {
            Task<bool> asking;
            try { asking = confirm(); }
            catch (Exception) { ct.ThrowIfCancellationRequested(); return false; }

            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(asking, cancelled.Task) != asking)
                {
                    _ = asking.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    ct.ThrowIfCancellationRequested();
                }
            }
            try { return await asking; }
            catch (Exception) { ct.ThrowIfCancellationRequested(); return false; }
        }

        /// <summary>측정이 예외를 내면 대체값으로 계속한다. 취소만 밖으로 던진다.</summary>
        static async Task<T> Guard<T>(Func<Task<T>> measure, T fallback, CancellationToken ct)
        {
            try
            {
                var value = await measure().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return value;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // 취소 때문에 생긴 다른 예외(IOException, ObjectDisposedException 등)는 실패가 아니라 취소다.
                ct.ThrowIfCancellationRequested();
                return fallback;
            }
        }

        /// <summary>첫 결과에서 다시 잴 단계를 고른다. 문제가 없으면 비어 있다.</summary>
        static HashSet<ScanStage> Plan(Report first, State s)
        {
            var todo = new HashSet<ScanStage>();
            if (first.Overall == Overall.Healthy) return todo;

            var seg = first.Segments;
            if (seg[Segment.PcRouter] == SegmentStatus.Slow || seg[Segment.RouterIsp] == SegmentStatus.Slow) todo.Add(ScanStage.Path);
            if (seg[Segment.IspSite] == SegmentStatus.Slow) todo.Add(ScanStage.Sites);
            if (first.Overall == Overall.Offline) { todo.Add(ScanStage.Pc); todo.Add(ScanStage.Path); todo.Add(ScanStage.Dns); }
            if (!first.Data.Path.Online) todo.Add(ScanStage.Sites);
            if (SegmentJudge.Judge(first.Data).DownloadWasReason) todo.Add(ScanStage.Download);

            var data = first.Data;
            foreach (var p in first.Problems)
            {
                switch (p.Id)
                {
                    case ProblemId.Dns: todo.Add(ScanStage.Dns); break;
                    case ProblemId.Proxy:
                    case ProblemId.UpdateSharing:
                    case ProblemId.AppUsage:
                    case ProblemId.Cable: todo.Add(ScanStage.Pc); break;
                    case ProblemId.AutoTuning: todo.Add(ScanStage.Pc); todo.Add(ScanStage.Download); break;
                    case ProblemId.Wifi: todo.Add(ScanStage.Pc); todo.Add(ScanStage.Path); break;
                    case ProblemId.Vpn:
                        todo.Add(ScanStage.Pc);
                        var sites = data.Sites ?? new List<SiteMeasure>();
                        bool anyUp = sites.Any(x => x.ConnectMs != null);
                        if (anyUp && sites.Count(x => x.ConnectMs == null || x.ConnectMs > Thresholds.SiteMs) >= Thresholds.SlowSiteCount)
                            todo.Add(ScanStage.Sites);
                        if (data.DownloadMbps is double d && d < Thresholds.MinDownloadMbps) todo.Add(ScanStage.Download);
                        break;
                }
            }

            // 첫 다운로드를 건너뛰었거나 한 번도 재지 못했다면 다시 재지 않는다(DownloadAsync도 막지만 Recheck 판단에서 뺀다).
            if (s.DownloadSkipped || s.DownloadsRun == 0) todo.Remove(ScanStage.Download);
            return todo;
        }
    }
}
