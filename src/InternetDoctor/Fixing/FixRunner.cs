using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>Before와 After는 "84 ms"처럼 단위가 붙은 숫자이고, 없으면 null이다.
    /// AfterIsDead는 바꾼 DNS 서버가 검사 때의 기준(ProblemJudge.IsDead)으로 죽은 것인지다. Target은 바꾸려던 설정의 기록이고, 바꿀 계획을 세우지 못했으면 null이다.</summary>
    internal sealed record FixResult(ProblemId Id, Outcome Outcome, string? Before, string? After, bool AfterIsDead = false, UndoEntry? Target = null);

    /// <summary>Declined나 UndoSaveFailed면 아무것도 바꾸지 않았고 Results는 비어 있다.
    /// StillOffline이면 끝난 뒤에 인터넷이 안 된다. 원래 안 되던 PC에서는 고친 것이나 확인되지 않은 변경이 남아 있을 때만 true다(되돌릴지 물어볼 때).
    /// WasOnline은 바꾸기 전에 인터넷이 되는 것을 확인했는지다.
    /// IsOriginalDnsSilent는 되돌린 뒤 인터넷이 안 되는 까닭이 원래의 DNS 서버가 답하지 않아서임을 확인했는지다.
    /// MayHaveChanged는 설정이 하나라도 바뀌었거나 바뀌었는지 알 수 없을 때 true다(확실히 실패했거나 확실히 되돌린 것, 건너뛴 것, 계획이 없던 것은 아니다).</summary>
    internal sealed record FixRun(bool Declined, bool UndoSaveFailed, bool StillOffline,
        IReadOnlyList<FixResult> Results, IReadOnlyList<(ProblemId Id, UndoCheck Check)> Skipped, bool WasOnline = true, bool MayHaveChanged = false, bool IsOriginalDnsSilent = false);

    /// <summary>고른 문제를 고치거나 고친 것을 되돌리고, 언제 멈춰도 되돌릴 수 있게 되돌리기 파일을 맞춰 둔다.
    /// 첫 변경 전에 취소되면 예외이고 파일은 그대로다. 그 뒤에 취소되면 파일까지 마무리하고 결과를 준다.</summary>
    internal sealed class FixRunner
    {
        static readonly (ProblemId, UndoCheck)[] NoneSkipped = new (ProblemId, UndoCheck)[0];
        readonly IProbes _probes;
        readonly ISettings _settings;
        readonly IElevated _elevated;
        readonly UndoStore _store;
        readonly Func<CancellationToken, Task<bool>> _webWorks;
        readonly Func<DateTime> _now;
        readonly Func<TimeSpan, Task> _wait;

        /// <summary>webWorks는 시스템 프록시 설정을 따르는 웹 접속이 되는지 알려준다(실제로는 WebCheck.WorksAsync).</summary>
        public FixRunner(IProbes probes, ISettings settings, IElevated elevated, UndoStore store,
            Func<CancellationToken, Task<bool>> webWorks, Func<DateTime> now, Func<TimeSpan, Task>? wait = null)
        {
            _probes = probes;
            _settings = settings;
            _elevated = elevated;
            _store = store;
            _webWorks = webWorks;
            _now = now;
            _wait = wait ?? Task.Delay;
        }

        enum End { Untouched, Done, Unsure }

        /// <summary>설정 하나의 변경과, 끝난 모양에 따라 되돌리기 파일에 남길 항목. null이면 남기지 않는다.</summary>
        sealed class Change
        {
            public Change(ProblemId id, FixOp to, Func<bool> isStillValid, UndoEntry during, UndoEntry? untouched, UndoEntry? done)
            {
                Id = id; To = to; IsStillValid = isStillValid; During = during; Untouched = untouched; Done = done;
            }

            public ProblemId Id { get; }
            public FixOp To { get; }
            /// <summary>바꾸기 직전에도 계획한 때의 값 그대로인지.</summary>
            public Func<bool> IsStillValid { get; }
            public UndoEntry During { get; }
            public UndoEntry? Untouched { get; }
            public UndoEntry? Done { get; }

            public Outcome Outcome { get; private set; } = Outcome.Failed;
            public End End { get; private set; } = End.Untouched;
            public void Finish(Outcome outcome, End end) { Outcome = outcome; End = end; }
            public UndoEntry? Entry => End == End.Done ? Done : End == End.Untouched ? Untouched : During;
        }

        /// <summary>report에서 고칠 수 있다고 한 문제 중 고른 것만 고친다. 설정을 읽고 쓰는 동안 부른 스레드를 막지 않는다.</summary>
        /// <param name="remeasuring">설정을 다 바꾸고 다시 재기 시작한 문제를 알린다.</param>
        public Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, CancellationToken ct, IProgress<ProblemId>? remeasuring = null) =>
            Task.Run(() => FixCoreAsync(report, chosen, remeasuring, ct));

        /// <summary>되돌릴 수 있는 항목을 되돌린다. 권한이 필요한 것은 한 번에 8개까지이고 나머지는 파일에 남아 다음에 되돌릴 수 있다.
        /// 되돌린 항목의 Outcome은 ChangedUnmeasured다. 원래 값이 죽은 DNS 서버나 프록시여도 사용자가 부탁한 대로 되돌려 두고, 연결이 끊겼다고 다시 바꾸지 않는다.</summary>
        public Task<FixRun> UndoAsync(CancellationToken ct) => Task.Run(() => UndoCoreAsync(ct));

        async Task<FixRun> FixCoreAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId>? remeasuring, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var problems = report.Problems.Where(p => FixPlan.CanFix(p) && chosen.Contains(p.Id)).ToList();
            if (problems.Count == 0) return Finished(new FixResult[0]);
            var file = _store.Load();
            if (file.Unreadable) return NotSaved(NoneSkipped);

            var planned = problems.Select(p => (Problem: p, Plan: FixPlan.TryCreate(p, report.Data.Pc, _settings))).ToList();
            var failed = planned.Where(x => x.Plan == null).Select(x => new FixResult(x.Problem.Id, Outcome.Failed, null, null)).ToList();
            if (failed.Count == planned.Count) return Finished(failed);

            var existing = file.Entries.Where(e => !HasNothingToUndo(e)).ToList();
            var added = planned.Where(x => x.Plan != null).Select(x => (x.Problem, Plan: x.Plan!,
                Entry: new UndoEntry(x.Problem.Id, x.Plan!.From.Encode(), x.Plan.To.Encode(), _now(), false, x.Plan.ProxyServer))).ToList();
            var during = UndoStore.Merge(existing, added.Select(a => a.Entry).ToList());
            var changes = added.Select(a =>
            {
                var merged = during.First(e => UndoStore.IsSameTarget(e, a.Entry));
                return new Change(a.Problem.Id, a.Plan.To,
                    () => FixPlan.TryCreate(a.Problem, report.Data.Pc, _settings)?.From.Encode() == a.Entry.RestoreOp,
                    merged, existing.FirstOrDefault(e => UndoStore.IsSameTarget(e, a.Entry)), merged with { Confirmed = true });
            }).ToList();

            var run = await RunAsync(file.Entries, during, changes, isFix: true, NoneSkipped, ct).ConfigureAwait(false);
            if (run.Declined || run.UndoSaveFailed) return run;
            var results = failed;
            foreach (var c in changes) results.Add(await ResultAsync(c, report, remeasuring, ct).ConfigureAwait(false));
            return run with { Results = results.OrderBy(r => problems.FindIndex(p => p.Id == r.Id)).ToList() };
        }

        async Task<FixRun> UndoCoreAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var file = _store.Load();
            if (file.Unreadable) return NotSaved(NoneSkipped);
            var checks = file.Entries.Select(e => (Entry: e, Check: UndoStore.Check(e, _settings))).ToList();
            var skipped = checks.Where(x => x.Check != UndoCheck.Ready).Select(x => (x.Entry.Id, x.Check)).ToList();
            var ready = checks.Where(x => x.Check == UndoCheck.Ready).Select(x => (x.Entry, To: FixOp.TryParse(x.Entry.RestoreOp)!)).ToList();
            var postponed = ready.Where(x => x.To.NeedsAdmin).Skip(ElevatedHost.MaxOps).ToList();
            var changes = ready.Except(postponed).Select(x => new Change(x.Entry.Id, x.To,
                () => UndoStore.Check(x.Entry, _settings) == UndoCheck.Ready,
                x.Entry with { Confirmed = false }, x.Entry, null)).ToList();
            if (changes.Count == 0) return new FixRun(false, false, false, new FixResult[0], skipped);

            var during = file.Entries.Select(e => changes.FirstOrDefault(c => ReferenceEquals(c.Untouched, e))?.During ?? e).ToList();
            var run = await RunAsync(file.Entries, during, changes, isFix: false, skipped, ct).ConfigureAwait(false);
            if (!run.StillOffline) return run;
            foreach (var dns in changes.Where(c => c.End == End.Done).Select(c => c.To).OfType<RestoreDns>())
                if (await Remeasure.IsSilentAsync(dns, _probes, ct).ConfigureAwait(false)) return run with { IsOriginalDnsSilent = true };
            return run;
        }

        static FixRun Finished(IReadOnlyList<FixResult> results) => new FixRun(false, false, false, results, NoneSkipped);
        static FixRun NotSaved(IReadOnlyList<(ProblemId, UndoCheck)> skipped) => new FixRun(false, true, false, new FixResult[0], skipped);

        /// <summary>시도했지만 원래 값 그대로인 항목. 남겨 두면 다음 변경이 여기에 합쳐진다.</summary>
        bool HasNothingToUndo(UndoEntry e)
        {
            if (e.Confirmed) return false;
            try { return FixOp.TryParse(e.RestoreOp)!.IsCurrent(_settings); }
            catch (Exception) { return false; }
        }

        /// <summary>파일 저장, 권한이 필요한 변경, 프록시, 파일 마무리, 연결 확인 순서다.
        /// before는 지금 파일의 항목, during은 바꾸는 동안의 항목이며 각 Change의 During은 during 안의 그 객체다.</summary>
        async Task<FixRun> RunAsync(IReadOnlyList<UndoEntry> before, IReadOnlyList<UndoEntry> during, IReadOnlyList<Change> changes, bool isFix,
            IReadOnlyList<(ProblemId, UndoCheck)> skipped, CancellationToken ct)
        {
            bool wasOnline = await WasOnlineAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!TrySave(during)) return NotSaved(skipped);

            var elevated = changes.Where(c => c.To.NeedsAdmin).ToList();
            bool hasBegun = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                var reply = elevated.Count == 0 ? null : await RunElevatedAsync(elevated, isFix && wasOnline, ct).ConfigureAwait(false);
                if (reply?.Declined == true)
                {
                    TrySave(before);
                    return new FixRun(true, false, false, new FixResult[0], skipped);
                }
                hasBegun = reply != null;
                if (reply?.Finished != false)
                    foreach (var c in changes.Where(c => !c.To.NeedsAdmin)) await ChangeProxyAsync(c, isFix, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 권한 쪽이 이미 일했으면 나머지만 하지 않고 결과를 준다
                if (!hasBegun)
                {
                    TrySave(before);
                    throw;
                }
            }

            // 저장하지 못해도 확인되지 않은 항목으로 남아 되돌릴 수 있다
            TrySave(during.Select(e => changes.FirstOrDefault(c => ReferenceEquals(c.During, e)) is Change c ? c.Entry : e)
                .Where(e => e != null).Select(e => e!).ToList());
            bool matters = wasOnline || changes.Any(c => c.Outcome == Outcome.RolledBack || c.End == End.Unsure || (isFix && c.End == End.Done));
            bool offline = matters && !await ElevatedHost.IsOnlineAsync(_settings, _wait).ConfigureAwait(false);
            return new FixRun(false, false, offline, changes.Select(Unmeasured).ToList(), skipped, wasOnline,
                MayHaveChanged: changes.Any(c => c.End != End.Untouched));
        }

        bool TrySave(IReadOnlyList<UndoEntry> entries)
        {
            try { _store.Save(entries); return true; }
            catch (Exception) { return false; }
        }

        /// <summary>확인하지 못했으면 원래 되던 것으로 보지 않는다.</summary>
        async Task<bool> WasOnlineAsync()
        {
            try { return await _settings.IsOnlineAsync().ConfigureAwait(false); }
            catch (Exception) { return false; }
        }

        /// <summary>취소 예외는 아무것도 시작되지 않았다는 뜻이다. 다른 예외는 어디까지 했는지 모르므로 끊긴 답으로 본다.</summary>
        async Task<ElevatedReply> RunElevatedAsync(IReadOnlyList<Change> changes, bool rollBackIfOffline, CancellationToken ct)
        {
            ElevatedReply reply;
            try { reply = await _elevated.RunAsync(changes.Select(c => c.To.Encode()).Distinct().ToList(), rollBackIfOffline, ct).ConfigureAwait(false); }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                reply = new ElevatedReply(false, false, new OpResult[0], null, e.Message);
            }
            if (reply.Declined) return reply;
            foreach (var c in changes)
            {
                string op = c.To.Encode();
                var result = reply.Finished ? reply.Results.FirstOrDefault(r => r.Op == op) : null;
                if (result?.Status == OpStatus.Applied) c.Finish(Outcome.ChangedUnmeasured, End.Done);
                else if (result?.Restored != true) c.Finish(Outcome.Failed, End.Unsure); // 되돌리지 못했으면 되돌렸다고 하지 않는다
                else c.Finish(result.Status == OpStatus.RolledBack ? Outcome.RolledBack : Outcome.Failed, End.Untouched);
            }
            return reply;
        }

        /// <summary>바꾸기 전에 취소되면 예외, 바꾼 뒤에는 예외가 나가지 않는다.
        /// 되돌리기는 원래의 죽은 프록시로 돌아가는 일일 수 있으므로 웹이 되는지 보지 않는다.</summary>
        async Task ChangeProxyAsync(Change c, bool isFix, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            bool? worked = isFix ? await WebWorksAsync(ct).ConfigureAwait(false) : null;
            ct.ThrowIfCancellationRequested();
            string server;
            try
            {
                if (!c.IsStillValid()) return;
                server = _settings.ReadProxyServer();
            }
            catch (Exception) { return; }
            try { _settings.Apply(c.To); }
            catch (Exception e)
            {
                c.Finish(Outcome.Failed, (e as SettingChangeException)?.Restored == true ? End.Untouched : End.Unsure);
                return;
            }
            c.Finish(Outcome.ChangedUnmeasured, End.Done);
            if (!isFix) return;

            bool? works;
            // 되던 웹이 끊겼는지는 취소해도 끝까지 확인한다
            try { works = await WebWorksAsync(worked == true ? CancellationToken.None : ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (worked == true && works != true) PutProxyBack(c, server); // 되던 연결은 확인하지 못해도 되돌린다
            else if (!ct.IsCancellationRequested) c.Finish(Compare(worked, works), End.Done);
        }

        /// <summary>막혀 있던 것을 확인했고 지금은 될 때만 좋아진 것이다. null은 확인하지 못한 것이다.</summary>
        static Outcome Compare(bool? worked, bool? works) =>
            works == null || (works == true && worked == null) ? Outcome.ChangedUnmeasured
            : works == true && worked == false ? Outcome.Improved : Outcome.NoChange;

        /// <summary>그사이 주소가 바뀌었으면 쓴 적 없는 프록시가 켜지므로 되돌리지 않는다. 여기서 실패한 예외의 Restored는 바뀐 값으로 남았다는 뜻이므로 쓰지 않는다.</summary>
        void PutProxyBack(Change c, string server)
        {
            try
            {
                if (_settings.ReadProxyServer() != server) throw new InvalidOperationException("proxy address changed");
                _settings.Apply(new SetProxyEnabled(!((SetProxyEnabled)c.To).Enabled));
                c.Finish(Outcome.RolledBack, End.Untouched);
            }
            catch (Exception) { c.Finish(Outcome.Failed, End.Unsure); }
        }

        /// <summary>확인하지 못했으면 null.</summary>
        async Task<bool?> WebWorksAsync(CancellationToken ct)
        {
            try { return await _webWorks(ct).ConfigureAwait(false); }
            catch (Exception) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception) { throw new OperationCanceledException(ct); }
        }

        static FixResult Unmeasured(Change c) => new FixResult(c.Id, c.Outcome, null, null, Target: c.During);

        async Task<FixResult> ResultAsync(Change c, Report report, IProgress<ProblemId>? remeasuring, CancellationToken ct)
        {
            if (c.End != End.Done || !(c.To is RestoreDns || c.To is SetAutoTuning)) return Unmeasured(c);
            remeasuring?.Report(c.Id);
            var measured = c.To is RestoreDns dns ? Remeasure.DnsAsync(report, dns, _probes, ct) : Remeasure.DownloadAsync(report, _probes, ct);
            return await measured.ConfigureAwait(false) with { Target = c.During };
        }
    }
}
