#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui.Demo
{
    /// <summary>검사는 가짜 PC로 하고, 고치기나 되돌리기의 끝과 그 뒤의 기록만 정해 둔 대로 준다.</summary>
    internal sealed class ScriptedDoctor : IDoctor
    {
        readonly IDoctor _pc;
        readonly FixRun _end;
        readonly UndoState _before, _after;
        bool _isDone;

        ScriptedDoctor(IDoctor pc, FixRun end, UndoState before, UndoState after) { _pc = pc; _end = end; _before = before; _after = after; }

        /// <summary>다 바꾸고 다시 재는 동안에 멈춘다.</summary>
        public bool HoldsRemeasuring;

        public static FixRun Run(bool isOffline, params (ProblemId Id, Outcome Outcome)[] results) => new FixRun(false, false, isOffline,
            results.Select(r => new FixResult(r.Id, r.Outcome, r.Id == ProblemId.Dns ? "84 ms" : null, null,
                AfterIsDead: r.Id == ProblemId.Dns && r.Outcome == Outcome.NoChange)).ToList(), new (ProblemId, UndoCheck)[0]);

        /// <summary>left는 끝난 뒤 되돌릴 수 있는 것. null이면 기록을 열지 못한다.</summary>
        public static Func<IDoctor, IDoctor> ForFix(FixRun end, params ProblemId[]? left) => pc => new ScriptedDoctor(pc, end, UndoState.Nothing, State(left));
        public static Func<IDoctor, IDoctor> ForUndo(FixRun end, params ProblemId[]? left) => pc => new ScriptedDoctor(pc, end, State(ProblemId.Dns), State(left));
        public static IDoctor Remeasuring(IDoctor pc) => new ScriptedDoctor(pc, Run(false), UndoState.Nothing, UndoState.Nothing) { HoldsRemeasuring = true };

        static UndoState State(params ProblemId[]? ids)
        {
            if (ids == null) return UndoState.Nothing with { File = new UndoLoad(new UndoEntry[0], false, Unreadable: true) };
            var entries = ids.Select(id => new UndoEntry(id, "sharing|3", "sharing|0", DateTime.Now, true)).ToList();
            return new UndoState(new UndoLoad(entries, false), entries);
        }

        public UndoState LoadUndo() => _isDone ? _after : _before;
        public bool HasWifi() => _pc.HasWifi();
        public Task<Report> ScanAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct) => _pc.ScanAsync(confirmMeteredDownload, progress, ct);

        public async Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId> remeasuring, CancellationToken ct)
        {
            if (HoldsRemeasuring)
            {
                remeasuring.Report(ProblemId.Dns);
                await Task.Delay(Timeout.Infinite, ct);
            }
            return End();
        }

        public Task<FixRun> UndoAsync(CancellationToken ct) => Task.FromResult(End());
        FixRun End() { _isDone = true; return _end; }
        public Task<ElevatedReply> FindAppAsync(CancellationToken ct) => _pc.FindAppAsync(ct);
        public Task DrainAsync() => Task.CompletedTask;
    }
}
#endif
