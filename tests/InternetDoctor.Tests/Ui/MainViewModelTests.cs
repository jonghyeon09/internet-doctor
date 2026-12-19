using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using InternetDoctor.Scanning;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class MainViewModelTests
    {
        readonly StubDoctor _doctor = new StubDoctor();
        readonly List<string> _copied = new List<string>(), _opened = new List<string>();
        Action<string>? _copy, _open;

        static TaskCompletionSource<T> Signal<T>() => new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task<T> UntilCancelled<T>(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); }

        MainViewModel Create()
        {
            var vm = new MainViewModel(_doctor, r => "report of " + r.TakenAt.Year, _copy ?? _copied.Add, _open ?? _opened.Add);
            vm.Start();
            return vm;
        }

        async Task<MainViewModel> Scanned(Report? report = null)
        {
            if (report != null) _doctor.OnScan = (_, __, ___) => Task.FromResult(report);
            var vm = Create();
            vm.Scan.Execute();
            await vm.Running;
            return vm;
        }

        static async Task Do(MainViewModel vm, Command command)
        {
            Assert.True(command.CanExecute());
            command.Execute();
            await vm.Running;
        }

        static Command[] Runners(MainViewModel vm) => new[] { vm.Scan, vm.Fix, vm.Undo, vm.FindApp, vm.ShowDetails, vm.CopyResult };

        // 시작과 되돌리기 기록

        [Fact]
        public void Damaged_undo_shows_notice_and_app_starts()
        {
            _doctor.Undoable = () => new UndoLoad(new UndoEntry[0], true);
            var vm = Create();
            Assert.Equal((Screen.Start, false, true), (vm.Screen, vm.HasUndo, vm.Scan.CanExecute()));
            Assert.Equal(Copy.UndoDamagedNothingLeft, vm.UndoNotice);

            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns) with { Damaged = true };
            vm = Create();
            Assert.Equal((Copy.UndoDamagedSomeLeft, true), (vm.UndoNotice, vm.HasUndo));
        }

        [Fact]
        public void Undo_file_that_cannot_be_opened_is_a_milder_notice()
        {
            _doctor.Undoable = () => new UndoLoad(new UndoEntry[0], false, true);
            var vm = Create();
            Assert.Equal((Copy.UndoUnreadable, false, true), (vm.UndoNotice, vm.HasUndo, vm.Scan.CanExecute()));
        }

        [Fact]
        public async Task Damage_stays_visible_until_the_app_closes_but_a_locked_file_can_open_again()
        {
            _doctor.Undoable = () => new UndoLoad(new UndoEntry[0], true);
            var vm = Create();
            _doctor.Undoable = () => Runs.Undo();
            await Do(vm, vm.Scan);
            Assert.Equal(Copy.UndoDamagedNothingLeft, vm.UndoNotice);

            _doctor.Undoable = () => new UndoLoad(new UndoEntry[0], false, true);
            vm = Create();
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            await Do(vm, vm.Scan);
            Assert.Equal((null, true), (vm.UndoNotice, vm.HasUndo));
        }

        [Fact]
        public void Nothing_can_run_before_the_undo_file_was_read()
        {
            var vm = new MainViewModel(_doctor, r => "", _copied.Add, _opened.Add);
            Assert.All(Runners(vm), c => Assert.False(c.CanExecute()));
            vm.Start();
            Assert.Equal(new[] { "load" }, _doctor.Calls);
            Assert.True(vm.Scan.CanExecute());
        }

        [Fact]
        public void Undo_is_offered_only_when_something_was_changed()
        {
            Assert.Equal((false, false), (Create().HasUndo, Create().Undo.CanExecute()));
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns, ProblemId.UpdateSharing);
            var vm = Create();
            Assert.Equal((true, true), (vm.HasUndo, vm.Undo.CanExecute()));
            Assert.Contains("2개", vm.UndoText);
        }

        [Fact]
        public void A_failing_undo_file_does_not_stop_the_app()
        {
            _doctor.Undoable = () => throw new InvalidOperationException("boom");
            Assert.Equal(Copy.UndoUnreadable, Create().UndoNotice);
        }

        // 검사

        [Fact]
        public async Task Scan_fills_the_map_and_shows_the_result()
        {
            var finish = Signal<Report>();
            IProgress<ScanStage>? progress = null;
            _doctor.OnScan = (_, p, __) => { progress = p; return finish.Task; };
            var vm = Create();
            vm.Scan.Execute();
            Assert.Equal((Screen.Scanning, true, true), (vm.Screen, vm.IsBusy, vm.CanClose));

            progress!.Report(ScanStage.Pc);
            Assert.Equal(new[] { LineKind.Measuring, LineKind.Waiting, LineKind.Waiting }, vm.ScanSegments.Select(s => s.Line));
            progress.Report(ScanStage.Sites);
            Assert.Equal(LineKind.Measured, vm.ScanSegments[0].Line);
            Assert.Equal(Copy.Stage(ScanStage.Sites), vm.ScanStatus);
            progress.Report(ScanStage.Recheck);
            Assert.All(vm.ScanSegments, s => Assert.Equal(LineKind.Measured, s.Line));

            finish.SetResult(Reports.Healthy());
            await vm.Running;
            Assert.Equal((Screen.Result, false, "정상이에요"), (vm.Screen, vm.IsBusy, vm.Result!.Headline));
        }

        [Fact]
        public async Task Cancel_returns_to_start()
        {
            _doctor.OnScan = (_, __, ct) => UntilCancelled<Report>(ct);
            var vm = Create();
            Assert.False(vm.Cancel.CanExecute());
            vm.Scan.Execute();
            await Do(vm, vm.Cancel);
            Assert.Equal((Screen.Start, false, null), (vm.Screen, vm.IsBusy, vm.Notice));
            Assert.True(vm.Scan.CanExecute());
        }

        [Fact]
        public async Task A_result_that_arrives_after_cancel_is_dropped()
        {
            var finish = Signal<Report>();
            _doctor.OnScan = (_, __, ___) => finish.Task;
            var vm = Create();
            vm.Scan.Execute();
            vm.Cancel.Execute();
            Assert.False(vm.Cancel.CanExecute()); // 한 번이면 된다
            finish.SetResult(Reports.Healthy());
            await vm.Running;
            Assert.Equal(Screen.Start, vm.Screen);
        }

        [Theory, InlineData(true), InlineData(false)]
        public async Task Metered_question_is_asked_in_the_window(bool accept)
        {
            bool? answer = null;
            _doctor.OnScan = async (ask, _, __) => { answer = await ask(); return Reports.Healthy(); };
            var vm = Create();
            Assert.False(vm.AcceptMetered.CanExecute());
            vm.Scan.Execute();
            Assert.Equal((Screen.Scanning, true, null), (vm.Screen, vm.IsAskingMetered, answer));
            await Do(vm, accept ? vm.AcceptMetered : vm.DeclineMetered);
            Assert.Equal((accept, false, Screen.Result), (answer, vm.IsAskingMetered, vm.Screen));
        }

        /// <summary>진짜 ScanRunner로 질문이 열린 채 취소한다.</summary>
        [Fact]
        public async Task Cancel_works_while_the_metered_question_is_open()
        {
            var m = Fakes.HealthyWired();
            var probes = InternetDoctor.Tests.Scanning.FakeProbes.From(m with { Pc = m.Pc with { IsMetered = true } });
            _doctor.OnScan = (ask, p, ct) => new ScanRunner(probes, () => DateTime.Now).RunAsync(ask, p, ct);
            var vm = Create();
            vm.Scan.Execute();
            Assert.True(SpinWait.SpinUntil(() => vm.IsAskingMetered, 5000));
            await Do(vm, vm.Cancel);
            Assert.Equal((Screen.Start, false, 0), (vm.Screen, vm.IsAskingMetered, probes.Count("Download")));
        }

        [Fact]
        public async Task Unexpected_scan_error_returns_to_start_with_a_message()
        {
            _doctor.OnScan = (_, __, ___) => throw new InvalidOperationException("boom");
            var vm = await Scanned();
            Assert.Equal((Screen.Start, Copy.Unexpected, false), (vm.Screen, vm.Notice, vm.IsBusy));
            Assert.True(vm.Scan.CanExecute());
        }

        // 고치기

        [Fact]
        public async Task Fix_button_hidden_when_healthy()
        {
            var vm = await Scanned(Reports.Healthy());
            Assert.Equal((Screen.Result, false, false), (vm.Screen, vm.HasFixes, vm.Fix.CanExecute()));
        }

        [Fact]
        public async Task Fix_button_disabled_when_nothing_checked()
        {
            var vm = await Scanned();
            Assert.Equal((true, true, "선택한 3개 고치기"), (vm.HasFixes, vm.Fix.CanExecute(), vm.FixButtonText));
            int refreshed = 0;
            vm.Fix.CanExecuteChanged += (_, __) => refreshed++;
            foreach (var f in vm.Result!.Fixes) f.IsChecked = false;
            Assert.Equal((true, false, 3), (vm.HasFixes, vm.Fix.CanExecute(), refreshed));
            vm.Fix.Execute();
            Assert.Equal(0, _doctor.Count("fix"));
        }

        [Fact]
        public async Task Only_checked_problems_are_fixed()
        {
            IReadOnlyList<ProblemId>? chosen = null;
            _doctor.OnFix = (c, _) => { chosen = c; return Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms"))); };
            var vm = await Scanned();
            foreach (var f in vm.Result!.Fixes) f.IsChecked = f.Id == ProblemId.Dns;
            await Do(vm, vm.Fix);
            Assert.Equal(new[] { ProblemId.Dns }, chosen);
            Assert.Equal((Screen.AfterFix, "좋아졌어요"), (vm.Screen, vm.After!.Title));
        }

        [Fact]
        public async Task Second_Fix_click_while_busy_is_ignored()
        {
            var finish = Signal<FixRun>();
            _doctor.OnFix = (_, __) => finish.Task;
            var vm = await Scanned();
            vm.Fix.Execute();
            vm.Fix.Execute();
            Assert.Equal((1, Screen.Fixing, true), (_doctor.Count("fix"), vm.Screen, vm.IsBusy));
            finish.SetResult(Runs.Of());
            await vm.Running;
            Assert.Equal(1, _doctor.Count("fix"));
        }

        [Fact]
        public async Task CanClose_is_false_while_fixing()
        {
            var finish = Signal<FixRun>();
            _doctor.OnFix = (_, __) => finish.Task;
            var vm = await Scanned();
            vm.Fix.Execute();
            Assert.False(vm.CanClose);
            Assert.False(vm.Cancel.CanExecute());
            Assert.Null(vm.Notice);
            Assert.False(vm.TryClose());
            Assert.Equal(Copy.CannotCloseNow, vm.Notice);
            finish.SetResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Failed)));
            await vm.Running;
            Assert.Equal((true, null, true), (vm.CanClose, vm.Notice, vm.TryClose()));
        }

        [Fact]
        public async Task CanClose_is_false_while_undoing()
        {
            var finish = Signal<FixRun>();
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            _doctor.OnUndo = _ => finish.Task;
            var vm = Create();
            vm.Undo.Execute();
            Assert.Equal((Screen.Fixing, false, false, Copy.UndoingBody), (vm.Screen, vm.CanClose, vm.TryClose(), vm.WorkingText));
            finish.SetResult(Runs.Of());
            await vm.Running;
        }

        [Fact]
        public async Task Every_command_is_off_during_every_kind_of_work()
        {
            var works = new (Func<MainViewModel, Command> Command, Action<Task> Hold)[]
            {
                (vm => vm.Scan, hold => _doctor.OnScan = async (_, __, ___) => { await hold; return Reports.AppUsage(); }),
                (vm => vm.Fix, hold => _doctor.OnFix = async (_, __) => { await hold; return Runs.Of(); }),
                (vm => vm.Undo, hold => _doctor.OnUndo = async _ => { await hold; return Runs.Of(); }),
                (vm => vm.FindApp, hold => _doctor.OnFindApp = async _ => { await hold; return Apps(null); }),
            };
            foreach (var (command, hold) in works)
            {
                _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
                _doctor.OnScan = (_, __, ___) => Task.FromResult(Reports.Of(Reports.Fixable().Data with { Pc = Reports.Fixable().Data.Pc with { UsageMbps = 30 } }));
                var vm = await Scanned();
                Assert.All(Runners(vm).Take(5), c => Assert.True(c.CanExecute()));
                var gate = Signal<bool>();
                hold(gate.Task);
                command(vm).Execute();
                Assert.True(vm.IsBusy);
                Assert.All(Runners(vm), c => Assert.False(c.CanExecute()));
                gate.SetResult(true);
                await vm.Running;
                Assert.False(vm.IsBusy);
            }
        }

        [Fact]
        public async Task Declined_fix_returns_to_the_result_and_says_nothing_changed()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(new FixRun(true, false, false, new FixResult[0], new (ProblemId, UndoCheck)[0]));
            var vm = await Scanned();
            vm.Result!.Fixes[1].IsChecked = false;
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.Result, Copy.FixDeclined), (vm.Screen, vm.Notice));
            Assert.False(vm.Result.Fixes[1].IsChecked); // 고른 것은 그대로
            Assert.True(vm.Fix.CanExecute());
        }

        [Fact]
        public async Task Fix_without_a_saved_undo_says_nothing_changed_and_why()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(new FixRun(false, true, false, new FixResult[0], new (ProblemId, UndoCheck)[0]));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.Result, Copy.FixNotSaved), (vm.Screen, vm.Notice));
        }

        [Fact]
        public async Task Mixed_outcomes_are_told_one_by_one_and_undo_is_advised()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(
                Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms"), Runs.Item(ProblemId.AutoTuning, Outcome.NoChange, "45 Mbps", "46 Mbps"),
                Runs.Item(ProblemId.UpdateSharing, Outcome.ChangedUnmeasured)));
            var vm = await Scanned();
            Assert.False(vm.HasUndo);
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning, ProblemId.UpdateSharing);
            await Do(vm, vm.Fix);
            Assert.Equal("3개 중 1개가 좋아졌어요", vm.After!.Title);
            Assert.Equal(new[] { "좋아졌어요", "차이가 없어요", "바꿨지만 효과는 확인할 수 없어요" }, vm.After.Items.Select(i => i.Word));
            Assert.Equal(new[] { true, false, false }, vm.After.Items.Select(i => i.IsGood));
            Assert.Equal((true, true), (vm.HasUndo, vm.After.IsUndoAdvised));
        }

        [Fact]
        public async Task Still_offline_offers_undo_only_if_something_can_be_undone()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)) with { StillOffline = true });
            var vm = await Scanned();
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            await Do(vm, vm.Fix);
            Assert.Equal((Copy.StillOfflineTitle, Copy.StillOfflineWithUndo, true, true), (vm.After!.Title, vm.After.Body, vm.HasUndo, vm.After.IsUndoAdvised));

            vm = await Scanned();
            _doctor.Undoable = () => Runs.Undo();
            await Do(vm, vm.Fix);
            Assert.Equal((Copy.StillOfflineTitle, Copy.StillOfflineNoUndo, false, false), (vm.After!.Title, vm.After.Body, vm.HasUndo, vm.After.IsUndoAdvised));
        }

        [Fact]
        public async Task All_failed_is_not_dressed_up()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Failed), Runs.Item(ProblemId.AutoTuning, Outcome.RolledBack)));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.AfterFix, "고치지 못했어요"), (vm.Screen, vm.After!.Title));
        }

        [Fact]
        public async Task Unexpected_fix_error_admits_the_settings_are_unknown()
        {
            _doctor.OnFix = (_, __) => throw new InvalidOperationException("boom");
            var vm = await Scanned();
            _doctor.Undoable = () => Runs.Unconfirmed(ProblemId.Dns);
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.Result, Copy.UnexpectedWhileChanging, true, true), (vm.Screen, vm.Notice, vm.HasUndo, vm.CanClose));
        }

        // 되돌리기

        async Task<MainViewModel> Undone(FixRun run, UndoLoad before, UndoLoad after)
        {
            _doctor.Undoable = () => before;
            _doctor.OnUndo = _ => { _doctor.Undoable = () => after; return Task.FromResult(run); };
            var vm = Create();
            await Do(vm, vm.Undo);
            return vm;
        }

        [Fact]
        public async Task All_undone_is_said_only_after_the_file_agrees()
        {
            var done = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured));
            var vm = await Undone(done, Runs.Undo(ProblemId.Dns), Runs.Undo());
            Assert.Equal((Screen.AfterFix, Copy.AllUndone, false), (vm.Screen, vm.After!.Title, vm.HasUndo));
            Assert.Equal(new[] { "load", "undo", "load" }, _doctor.Calls);
            Assert.Equal(Copy.UndoneWord, vm.After.Items.Single().Word);

            vm = await Undone(done, Runs.Undo(ProblemId.Dns), Runs.Unconfirmed(ProblemId.Dns));
            Assert.Equal((Copy.UndoFinished, Copy.UndoLeft(1), true), (vm.After!.Title, vm.After.Body, vm.HasUndo));

            vm = await Undone(done, Runs.Undo(ProblemId.Dns), new UndoLoad(new UndoEntry[0], false, true));
            Assert.Equal((Copy.UndoFinished, Copy.UndoNotSure), (vm.After!.Title, vm.After.Body));
        }

        [Theory, InlineData(UndoCheck.ChangedElsewhere, "다른 곳에서"), InlineData(UndoCheck.AdapterMissing, "다시 연결")]
        internal async Task Skipped_items_are_listed_with_their_reason(UndoCheck check, string reason)
        {
            var run = Runs.Of(Runs.Item(ProblemId.UpdateSharing, Outcome.ChangedUnmeasured)) with { Skipped = new[] { (ProblemId.Dns, check) } };
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns, ProblemId.UpdateSharing), Runs.Undo(ProblemId.Dns));
            Assert.Equal(Copy.UndoIncomplete, vm.After!.Title);
            Assert.Null(vm.After.Body); // 건너뛴 것은 다시 눌러도 같다
            Assert.Equal(Copy.UndoSkippedWord, vm.After.Items[1].Word);
            Assert.Contains(reason, vm.After.Items[1].Sentence);
        }

        [Fact]
        public async Task Failed_undo_is_not_called_done()
        {
            var run = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.RolledBack), Runs.Item(ProblemId.AutoTuning, Outcome.Failed));
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning), Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning));
            Assert.Equal(Copy.UndoIncomplete, vm.After!.Title);
            Assert.All(vm.After.Items, i => Assert.Equal((Copy.UndoFailedWord, false), (i.Word, i.IsGood)));
        }

        [Fact]
        public async Task Offline_after_undo_is_said_first()
        {
            var run = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)) with { StillOffline = true };
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns), Runs.Undo());
            Assert.Equal((Copy.StillOfflineTitle, Copy.StillOfflineNoUndo), (vm.After!.Title, vm.After.Body));
        }

        [Fact]
        public async Task Damaged_history_is_never_called_all_undone()
        {
            var vm = await Undone(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)), Runs.Undo(ProblemId.Dns) with { Damaged = true }, Runs.Undo());
            Assert.Equal((Copy.UndoFinished, Copy.UndoDamagedNothingLeft), (vm.After!.Title, vm.UndoNotice));
        }

        [Fact]
        public async Task Declined_undo_stays_where_it_was()
        {
            var declined = new FixRun(true, false, false, new FixResult[0], new (ProblemId, UndoCheck)[0]);
            var vm = await Undone(declined, Runs.Undo(ProblemId.Dns), Runs.Undo(ProblemId.Dns));
            Assert.Equal((Screen.Start, Copy.FixDeclined, true), (vm.Screen, vm.Notice, vm.HasUndo));

            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange)));
            vm = await Scanned();
            await Do(vm, vm.Fix);
            await Do(vm, vm.Undo);
            Assert.Equal((Screen.AfterFix, Copy.FixDeclined, true), (vm.Screen, vm.Notice, vm.After!.IsFix));
        }

        // 앱 찾기

        static ElevatedReply Apps(IReadOnlyList<AppUsage>? apps, bool declined = false) => new ElevatedReply(declined, true, new OpResult[0], apps, null);

        async Task<AppFinder> Found(Func<CancellationToken, Task<ElevatedReply>> reply)
        {
            _doctor.OnFindApp = reply;
            var vm = await Scanned(Reports.AppUsage());
            await Do(vm, vm.FindApp);
            Assert.Equal(Screen.Result, vm.Screen);
            return vm.Result!.Advice.Single().App!;
        }

        [Fact]
        public async Task No_answer_and_undetermined_are_told_apart()
        {
            Assert.Equal(Copy.AppsDeclined, (await Found(_ => Task.FromResult(Apps(null, true)))).Message);
            Assert.Equal(Copy.AppsNoAnswer, (await Found(_ => Task.FromResult(Apps(null)))).Message);
            var empty = await Found(_ => Task.FromResult(Apps(new AppUsage[0])));
            Assert.StartsWith("어떤 앱인지 확인할 수 없어요", empty.Message);
            Assert.Empty(empty.Apps);
        }

        [Fact]
        public async Task App_names_are_shown_as_trimmed_plain_text()
        {
            var app = await Found(_ => Task.FromResult(Apps(new[] { new AppUsage("game", 31.4), new AppUsage(new string('가', 60) + "\u202e\n", 2) })));
            Assert.Equal(Copy.AppsFound, app.Message);
            Assert.Equal(new AppRow("game", "약 31메가"), app.Apps[0]);
            Assert.Equal(new string('가', 30) + "…", app.Apps[1].Name);
        }

        [Fact]
        public async Task Looking_for_the_app_can_be_stopped()
        {
            _doctor.OnFindApp = ct => UntilCancelled<ElevatedReply>(ct);
            var vm = await Scanned(Reports.AppUsage());
            vm.FindApp.Execute();
            var app = vm.Result!.Advice.Single().App!;
            Assert.Equal((true, true, true), (app.IsFinding, vm.IsBusy, vm.CanClose));
            await Do(vm, vm.Cancel);
            Assert.Equal((Screen.Result, false, Copy.AppsStopped), (vm.Screen, app.IsFinding, app.Message));
        }

        [Fact]
        public async Task Find_app_is_offered_only_for_high_usage() => Assert.False((await Scanned(Reports.Fixable())).FindApp.CanExecute());

        // 자세히, 복사, 링크

        [Fact]
        public async Task Details_open_from_the_result_and_go_back()
        {
            var vm = Create();
            Assert.False(vm.ShowDetails.CanExecute());
            await Do(vm, vm.Scan);
            vm.ShowDetails.Execute();
            Assert.Equal(Screen.Details, vm.Screen);
            Assert.NotEmpty(vm.Details!.Groups);
            vm.Back.Execute();
            Assert.Equal(Screen.Result, vm.Screen);
            await Do(vm, vm.Fix);
            vm.ShowDetails.Execute();
            vm.Back.Execute();
            Assert.Equal(Screen.AfterFix, vm.Screen);
        }

        [Fact]
        public async Task Copy_puts_the_report_on_the_clipboard()
        {
            var vm = await Scanned();
            Assert.False(vm.CopyResult.CanExecute());
            vm.ShowDetails.Execute();
            vm.CopyResult.Execute();
            Assert.Equal((Copy.Copied, "report of 2026"), (vm.Notice, _copied.Single()));
        }

        [Fact]
        public async Task A_busy_clipboard_only_shows_a_message()
        {
            _copy = _ => throw new System.Runtime.InteropServices.COMException("busy");
            var vm = await Scanned();
            vm.ShowDetails.Execute();
            vm.CopyResult.Execute();
            Assert.Equal((Copy.CopyFailed, Screen.Details), (vm.Notice, vm.Screen));
        }

        [Fact]
        public async Task Location_settings_open_only_on_a_click()
        {
            var vm = await Scanned(Reports.WifiDenied());
            vm.ShowDetails.Execute();
            Assert.Empty(_opened);
            vm.OpenLocationSettings.Execute();
            Assert.Equal("ms-settings:privacy-location", _opened.Single());

            _open = _ => throw new InvalidOperationException();
            vm = await Scanned(Reports.WifiDenied());
            vm.ShowDetails.Execute();
            vm.OpenLocationSettings.Execute();
            Assert.Equal(Copy.LinkFailed, vm.Notice);
        }

        // 닫기

        [Fact]
        public async Task Closing_during_a_scan_cancels_it_waits_and_then_drains()
        {
            var stopped = Signal<bool>();
            _doctor.OnScan = async (_, __, ct) =>
            {
                try { return await UntilCancelled<Report>(ct); }
                finally { await stopped.Task; _doctor.Calls.Add("scan ended"); }
            };
            var vm = Create();
            vm.Scan.Execute();
            Assert.True(vm.TryClose());
            var closing = vm.ShutdownAsync();
            await Task.Delay(50);
            Assert.False(closing.IsCompleted);
            Assert.DoesNotContain("drain", _doctor.Calls);
            stopped.SetResult(true);
            await closing;
            Assert.Equal(new[] { "load", "scan", "scan ended", "drain" }, _doctor.Calls);
            Assert.All(Runners(vm), c => Assert.False(c.CanExecute()));
        }

        [Fact]
        public async Task Closing_while_looking_for_the_app_cancels_it()
        {
            _doctor.OnFindApp = ct => UntilCancelled<ElevatedReply>(ct);
            var vm = await Scanned(Reports.AppUsage());
            vm.FindApp.Execute();
            Assert.True(vm.TryClose());
            await vm.ShutdownAsync();
            Assert.Equal("drain", _doctor.Calls.Last());
        }

        [Fact]
        public async Task Closing_when_idle_still_waits_for_measurements_cancelled_earlier()
        {
            var vm = Create();
            await vm.ShutdownAsync();
            Assert.Equal(new[] { "load", "drain" }, _doctor.Calls);
        }

        [Fact]
        public async Task Unexpected_window_error_shows_a_message()
        {
            var vm = await Scanned();
            vm.ShowUnexpected();
            Assert.Equal((Screen.Result, Copy.Unexpected), (vm.Screen, vm.Notice));
        }
    }
}
