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

        public Doctor(IProbes probes, ISettings settings, IElevated elevated, UndoStore store, Func<CancellationToken, Task<bool>> webWorks)
        {
            _scan = new ScanRunner(probes, () => DateTime.Now);
            _fix = new FixRunner(probes, settings, elevated, store, webWorks, () => DateTime.Now);
            _settings = settings;
            _elevated = elevated;
            _store = store;
        }

        public UndoState LoadUndo()
        {
            var file = _store.Load();
            return new UndoState(file, file.Entries.Where(e => UndoStore.Check(e, _settings) == UndoCheck.Ready).ToList());
        }

        public Task<Report> ScanAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct) =>
            _scan.RunAsync(confirmMeteredDownload, progress, ct);

        public Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId> remeasuring, CancellationToken ct) =>
            _fix.FixAsync(report, chosen, ct, remeasuring);

        public Task<FixRun> UndoAsync(CancellationToken ct) => _fix.UndoAsync(ct);

        /// <summary>설정을 바꾸지 않으므로 연결 여부는 쓰이지 않는다.</summary>
        public Task<ElevatedReply> FindAppAsync(CancellationToken ct) => _elevated.RunAsync(AppUsage, false, ct);

        public Task DrainAsync() => ProbeTasks.DrainAsync(DrainLimit);
    }
}
