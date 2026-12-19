using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui
{
    /// <summary>화면의 요청을 검사, 고치기, 권한 쪽 코드에 잇는다.</summary>
    internal sealed class Doctor : IDoctor
    {
        static readonly string[] AppUsage = { ElevatedHost.AppUsageOp };
        static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);
        readonly ScanRunner _scan;
        readonly FixRunner _fix;
        readonly ISettings _settings;
        readonly IElevated _elevated;
        readonly UndoStore _store;
        readonly LastReportFile? _last;
        readonly Func<bool>? _hasWifi;

        public Doctor(IProbes probes, ISettings settings, IElevated elevated, UndoStore store, Func<CancellationToken, Task<bool>> webWorks, LastReportFile? last = null, Func<bool>? hasWifi = null)
        {
            _scan = new ScanRunner(probes, () => DateTime.Now);
            _fix = new FixRunner(probes, settings, elevated, store, webWorks, () => DateTime.Now);
            _settings = settings;
            _elevated = elevated;
            _store = store;
            _last = last;
            _hasWifi = hasWifi;
        }

        public bool HasWifi() => _hasWifi?.Invoke() == true;

        public UndoState LoadUndo()
        {
            var file = _store.Load();
            var checks = file.Entries.Select(e => (Entry: e, Check: UndoStore.Check(e, _settings))).ToList();
            return new UndoState(file, checks.Where(x => x.Check == UndoCheck.Ready).Select(x => x.Entry).ToList(), checks.Any(x => x.Check == UndoCheck.AdapterMissing));
        }

        /// <summary>끝난 검사의 결과는 마지막 결과 파일에도 둔다. 취소된 검사는 저장하지 않고, 저장이 실패해도 결과는 그대로 돌려준다.</summary>
        public async Task<Report> ScanAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct)
        {
            var report = await _scan.RunAsync(confirmMeteredDownload, progress, ct);
            ct.ThrowIfCancellationRequested();
            if (_last != null) await Task.Run(() => _last.TrySave(report));
            return report;
        }

        public Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId> remeasuring, CancellationToken ct) =>
            _fix.FixAsync(report, chosen, ct, remeasuring);

        public Task<FixRun> UndoAsync(CancellationToken ct) => _fix.UndoAsync(ct);

        /// <summary>설정을 바꾸지 않으므로 연결 여부는 쓰이지 않는다.</summary>
        public Task<ElevatedReply> FindAppAsync(CancellationToken ct) => _elevated.RunAsync(AppUsage, false, ct);

        public Task DrainAsync() => ProbeTasks.DrainAsync(DrainLimit);
    }
}
