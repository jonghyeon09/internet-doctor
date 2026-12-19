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
            var vm = new MainViewModel(_doctor, (r, changed) => "report of " + r.TakenAt.Year + (changed ? " changed" : ""), _copy ?? _copied.Add, _open ?? _opened.Add);
            return Runs.Started(vm);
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

        /// <summary>단추 없이 까닭만 알린다. 기록 자체에 문제가 있으면 그 안내가 먼저다.</summary>
        [Fact]
        public async Task Missing_adapter_is_explained_unless_a_notice_already_does()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            Assert.Null(Create().AdapterText);

            _doctor.IsReady = _ => false;
            _doctor.IsAdapterMissing = true;
            var vm = Create();
            Assert.Equal((Copy.UndoAdapterMissing, false, false, (string?)null), (vm.AdapterText, vm.HasUndo, vm.Undo.CanExecute(), vm.UndoNotice));

            // 다시 꽂으면 검사한 뒤에는 되돌릴 수 있다
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            _doctor.IsReady = _ => true;
            _doctor.IsAdapterMissing = false;
            await Do(vm, vm.Scan);
            Assert.Equal(((string?)null, true), (vm.AdapterText, vm.HasUndo));
            Assert.Contains(nameof(vm.AdapterText), changed);

            _doctor.IsAdapterMissing = true;
            foreach (var file in new[] { Runs.Undo(ProblemId.Dns) with { Damaged = true }, Runs.Unreadable })
            {
                _doctor.Undoable = () => file;
                vm = Create();
                Assert.NotNull(vm.UndoNotice);
                Assert.Null(vm.AdapterText);
            }
        }

        [Fact]
        public void Location_prompt_is_announced_only_on_pcs_with_wifi()
        {
            Assert.Null(Create().LocationText);
            _doctor.Wifi = () => true;
            Assert.Equal(Copy.StartLocation, Create().LocationText);
            _doctor.Wifi = () => throw new InvalidOperationException();
            var vm = Create();
            Assert.Equal((null, true), (vm.LocationText, vm.Scan.CanExecute()));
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
        public async Task Nothing_can_run_before_the_undo_file_was_read_on_another_thread()
        {
            using (var gate = new ManualResetEventSlim())
            {
                int caller = 0, reader = 0;
                _doctor.Undoable = () => { reader = Thread.CurrentThread.ManagedThreadId; gate.Wait(reader == caller ? 0 : 10000); return Runs.Undo(); };
                var vm = new MainViewModel(_doctor, (r, c) => "", _copied.Add, _opened.Add);
                Assert.All(Runners(vm), c => Assert.False(c.CanExecute()));
                caller = Thread.CurrentThread.ManagedThreadId;
                var starting = vm.StartAsync();
                Assert.False(starting.IsCompleted); // 화면을 막지 않는다
                Assert.All(Runners(vm), c => Assert.False(c.CanExecute()));
                gate.Set();
                await starting;
                Assert.NotEqual(caller, reader);
                Assert.True(vm.Scan.CanExecute());
            }
            Assert.Equal(new[] { "load" }, _doctor.Calls);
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
        public async Task Undo_is_not_offered_for_entries_that_cannot_be_undone_now()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns, ProblemId.UpdateSharing);
            _doctor.IsReady = e => e.Id == ProblemId.Dns;
            var vm = Create();
            Assert.True(vm.HasUndo);
            Assert.Contains("1개", vm.UndoText);

            _doctor.IsReady = _ => false;
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", "83 ms")));
            vm = Create();
            Assert.Equal((false, false), (vm.HasUndo, vm.Undo.CanExecute()));
            await Do(vm, vm.Scan);
            Assert.False(vm.HasUndo);
            await Do(vm, vm.Fix);
            Assert.Equal((false, false), (vm.HasUndo, vm.After!.IsUndoAdvised));
            Assert.DoesNotContain("되돌리기", vm.After.Body ?? "");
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

        const string Plain = "report of 2026", Changed = "report of 2026 changed";

        async Task<string> CopiedFromDetails(MainViewModel vm)
        {
            vm.ShowDetails.Execute();
            vm.CopyResult.Execute();
            var text = _copied.Last();
            vm.Back.Execute();
            return text;
        }

        [Fact]
        public async Task Copied_text_after_a_fix_says_the_values_are_from_before_it()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms")));
            var vm = await Scanned();
            Assert.Equal(Plain, await CopiedFromDetails(vm));
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.AfterFix, true), (vm.Screen, vm.SettingsMayHaveChanged));
            Assert.Equal(Changed, await CopiedFromDetails(vm));
        }

        [Fact]
        public async Task A_declined_or_unsaved_fix_leaves_the_copied_text_plain()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(new FixRun(true, false, false, new FixResult[0], new (ProblemId, UndoCheck)[0]));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.Result, false), (vm.Screen, vm.SettingsMayHaveChanged));
            Assert.Equal(Plain, await CopiedFromDetails(vm));

            _doctor.OnFix = (_, __) => Task.FromResult(new FixRun(false, true, false, new FixResult[0], new (ProblemId, UndoCheck)[0]));
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.Result, false), (vm.Screen, vm.SettingsMayHaveChanged));
            Assert.Equal(Plain, await CopiedFromDetails(vm));
        }

        [Fact]
        public async Task A_fix_that_failed_midway_is_treated_as_changed()
        {
            _doctor.OnFix = (_, __) => throw new InvalidOperationException("boom");
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal(Screen.Result, vm.Screen);
            Assert.Equal(Changed, await CopiedFromDetails(vm));
        }

        [Fact]
        public async Task An_undo_that_applied_something_or_failed_midway_is_treated_as_changed()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            _doctor.OnUndo = _ => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)));
            var vm = await Scanned();
            await Do(vm, vm.Undo);
            Assert.Equal((Screen.AfterFix, true), (vm.Screen, vm.SettingsMayHaveChanged));

            _doctor.OnUndo = _ => throw new InvalidOperationException("boom");
            vm = await Scanned();
            Assert.False(vm.SettingsMayHaveChanged);
            await Do(vm, vm.Undo);
            Assert.Equal(Screen.Result, vm.Screen);
            Assert.Equal(Changed, await CopiedFromDetails(vm));
        }

        static FixRun Failed(ProblemId id) => Runs.Of(Runs.Item(id, Outcome.Failed));

        [Fact]
        public async Task A_fix_where_everything_certainly_failed_leaves_the_copied_text_plain()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Failed(ProblemId.Dns));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.AfterFix, false), (vm.Screen, vm.SettingsMayHaveChanged));
            vm.ShowDetails.Execute();
            vm.CopyResult.Execute();
            Assert.Equal(Plain, _copied.Single());
        }

        [Fact]
        public async Task An_undo_where_everything_was_skipped_changes_nothing()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            _doctor.OnUndo = _ => Task.FromResult(Runs.Skipping(Runs.Of(), ProblemId.Dns));
            var vm = await Scanned();
            await Do(vm, vm.Undo);
            Assert.Equal((Screen.AfterFix, false), (vm.Screen, vm.SettingsMayHaveChanged));
        }

        [Fact]
        public async Task A_later_run_that_changes_nothing_does_not_clear_an_earlier_change()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms")));
            _doctor.OnUndo = _ => Task.FromResult(Runs.Skipping(Runs.Of(), ProblemId.Dns));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.True(vm.SettingsMayHaveChanged);
            await Do(vm, vm.Undo);
            Assert.Equal((Screen.AfterFix, true), (vm.Screen, vm.SettingsMayHaveChanged));
            vm.ShowDetails.Execute(); // 고친 결과가 아니므로 못 연다
            await Do(vm, vm.Scan);
            Assert.False(vm.SettingsMayHaveChanged);
        }

        [Fact]
        public async Task A_declined_undo_leaves_the_copied_text_plain()
        {
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            _doctor.OnUndo = _ => Task.FromResult(new FixRun(true, false, false, new FixResult[0], new (ProblemId, UndoCheck)[0]));
            var vm = await Scanned();
            await Do(vm, vm.Undo);
            Assert.Equal((Screen.Result, false), (vm.Screen, vm.SettingsMayHaveChanged));
            Assert.Equal(Plain, await CopiedFromDetails(vm));
        }

        [Fact]
        public async Task A_new_scan_clears_the_changed_line()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms")));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.True(vm.SettingsMayHaveChanged);
            await Do(vm, vm.Scan);
            Assert.Equal((Screen.Result, false), (vm.Screen, vm.SettingsMayHaveChanged));
            Assert.Equal(Plain, await CopiedFromDetails(vm));
        }

        [Fact]
        public async Task A_cancelled_new_scan_keeps_the_changed_line()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved, "84 ms", "12 ms")));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            var started = Signal<bool>();
            _doctor.OnScan = (_, __, ct) => { started.SetResult(true); return UntilCancelled<Report>(ct); };
            vm.Scan.Execute();
            await started.Task;
            vm.Cancel.Execute();
            await vm.Running;
            Assert.True(vm.SettingsMayHaveChanged);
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
        public async Task Mixed_outcomes_are_told_one_by_one_and_scanning_again_comes_first()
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
            Assert.Equal((true, false), (vm.HasUndo, vm.After.IsUndoAdvised)); // 좋아진 것까지 되돌리는 일을 권하지 않는다
            Assert.Contains("좋아진 것까지", vm.After.Body);
        }

        [Fact]
        public async Task Undo_is_advised_when_nothing_improved()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", "83 ms"), Runs.Item(ProblemId.UpdateSharing, Outcome.ChangedUnmeasured)));
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns, ProblemId.UpdateSharing);
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((true, Copy.UndoAdvised), (vm.After!.IsUndoAdvised, vm.After.Body));
        }

        [Fact]
        public async Task A_new_address_server_that_does_not_answer_is_not_called_the_same()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", null, isDead: true)));
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            var item = vm.After!.Items.Single();
            Assert.DoesNotContain("차이가 없", item.Word + item.Sentence);
            Assert.Contains("답하지 않", item.Word);
            Assert.True(vm.After.IsUndoAdvised);
            Assert.Contains("답하지 않", vm.After.Body);
            Assert.Contains("되돌리기", vm.After.Body);
        }

        /// <summary>주소 서버가 답하지 않으면 다른 것이 좋아졌어도 웹 전체가 멈출 수 있다.</summary>
        [Fact]
        public void A_silent_address_server_makes_undo_primary_even_if_something_else_improved()
        {
            var run = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", null, isDead: true), Runs.Item(ProblemId.AutoTuning, Outcome.Improved, "45 Mbps", "93 Mbps"));
            var after = AfterModel.ForFix(run, Runs.State(Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning)));
            Assert.True(after.IsUndoAdvised);
            Assert.Contains("답하지 않", after.Body);
            Assert.Contains("좋아진 것까지", after.Body);

            // 주소 서버를 지금 되돌릴 수 없으면 권하지 않는다
            after = AfterModel.ForFix(run, Runs.State(Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning), e => e.Id == ProblemId.AutoTuning));
            Assert.False(after.IsUndoAdvised);
            Assert.False(AfterModel.ForFix(run, Runs.State(Runs.Undo(ProblemId.Dns), _ => false)).IsUndoAdvised);
        }

        /// <summary>몇 번은 답했어도 검사 때의 기준으로 죽은 서버면 답하지 않는 것이다.</summary>
        [Fact]
        public void A_server_that_answered_only_a_few_times_is_shown_as_not_answering()
        {
            var after = AfterModel.ForFix(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", "10 ms", isDead: true)), Runs.State(Runs.Undo(ProblemId.Dns)));
            Assert.Contains("답하지 않", after.Items.Single().Word);
            Assert.Contains("답하지 않", after.Body);
            Assert.True(after.IsUndoAdvised);
            after = AfterModel.ForFix(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", "80 ms")), Runs.State(Runs.Undo(ProblemId.Dns)));
            Assert.Equal("차이가 없어요", after.Items.Single().Word);
        }

        static string FailedUndoSentence(UndoState left)
        {
            var after = AfterModel.ForUndo(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Failed)), left);
            Assert.Contains("확인하지 못했", after.Items.Single().Sentence);
            return after.Items.Single().Sentence;
        }

        [Fact]
        public void A_failed_undo_that_is_ready_can_be_pressed_again() =>
            Assert.Contains("되돌리기를 다시 눌러", FailedUndoSentence(Runs.State(Runs.Unconfirmed(ProblemId.Dns))));

        [Fact]
        public void A_failed_undo_whose_original_value_is_already_there_asks_for_a_scan()
        {
            string sentence = FailedUndoSentence(Runs.State(Runs.Unconfirmed(ProblemId.Dns, ProblemId.UpdateSharing), e => e.Id != ProblemId.Dns));
            Assert.DoesNotContain("되돌리기", sentence); // 다른 항목의 단추가 있어도
            Assert.Contains("다시 검사", sentence);
        }

        [Fact]
        public void A_failed_undo_with_a_locked_record_asks_for_a_scan()
        {
            string sentence = FailedUndoSentence(Runs.State(Runs.Unreadable));
            Assert.DoesNotContain("되돌리기", sentence);
            Assert.Contains("다시 검사", sentence);
        }

        /// <summary>같은 문제라도 랜과 와이파이의 기록은 서로 다른 항목이다.</summary>
        [Fact]
        public void Entries_of_another_adapter_do_not_count_as_the_same_item()
        {
            UndoEntry Dns(string adapter) => new UndoEntry(ProblemId.Dns, $"dnsset|{adapter}|dhcp|dhcp", $"dnsset|{adapter}|1.1.1.1|dhcp", new DateTime(2026, 12, 18), false);
            var lan = Dns("{00000000-0000-0000-0000-000000000001}");
            var wifi = Dns("{00000000-0000-0000-0000-000000000002}");
            var left = Runs.State(new UndoLoad(new[] { lan, wifi }, false), e => e == wifi);
            var failed = new FixResult(ProblemId.Dns, Outcome.Failed, null, null, Target: lan);
            Assert.DoesNotContain("되돌리기", AfterModel.ForUndo(Runs.Of(failed), left).Items.Single().Sentence);
            Assert.Contains("되돌리기", AfterModel.ForUndo(Runs.Of(failed with { Target = wifi }), left).Items.Single().Sentence);
        }

        [Fact]
        public async Task A_run_without_results_is_not_called_better()
        {
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Copy.NothingFixed, false), (vm.After!.Title, vm.After.IsUndoAdvised));
        }

        [Fact]
        public async Task Measuring_again_is_told_apart_from_changing()
        {
            var finish = Signal<FixRun>();
            _doctor.OnFix = (_, __) => finish.Task;
            var vm = await Scanned();
            vm.Fix.Execute();
            Assert.Equal((Copy.ChangingTitle, Copy.FixingBody), (vm.WorkingTitle, vm.WorkingText));
            vm.TryClose();
            Assert.Equal(Copy.CannotCloseNow, vm.Notice);
            _doctor.Remeasuring!.Report(ProblemId.Dns);
            Assert.True(SpinWait.SpinUntil(() => vm.WorkingTitle == Copy.RemeasuringTitle, 5000), "title");
            Assert.True(SpinWait.SpinUntil(() => vm.Notice == Copy.CannotCloseMeasuring, 5000), "open message");
            Assert.Equal((Copy.RemeasuringBody, false, false), (vm.WorkingText, vm.CanClose, vm.TryClose()));
            Assert.Equal(Copy.CannotCloseMeasuring, vm.Notice);
            finish.SetResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved)));
            await vm.Running;
            _doctor.Remeasuring.Report(ProblemId.Dns); // 늦게 온 알림
            await Task.Delay(50);
            Assert.Equal((Screen.AfterFix, (string?)null), (vm.Screen, vm.Notice));
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            await Do(vm, vm.Scan);
            var undoing = Signal<FixRun>();
            _doctor.OnUndo = _ => undoing.Task;
            vm.Undo.Execute();
            Assert.Equal(Copy.ChangingTitle, vm.WorkingTitle); // 다음 일에 남지 않는다
            undoing.SetResult(Runs.Of());
            await vm.Running;
        }

        // 고치거나 되돌린 뒤에 인터넷이 안 될 때

        static void SaysRouterAndScan(AfterModel after)
        {
            Assert.Contains("공유기", after.Body);
            Assert.Contains("다시 검사", after.Body);
        }

        [Fact]
        public void Offline_with_a_locked_record_never_says_there_is_nothing_to_undo()
        {
            var run = Runs.Offline(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)));
            foreach (var after in new[] { AfterModel.ForFix(run, Runs.State(Runs.Unreadable)), AfterModel.ForUndo(run, Runs.State(Runs.Unreadable)),
                AfterModel.ForFix(run with { WasOnline = false }, Runs.State(Runs.Unreadable)) })
            {
                Assert.Contains("기록을 지금 열 수 없", after.Body);
                Assert.DoesNotContain("설정은 없", after.Body);
                Assert.DoesNotContain("바꾼 설정 때문", after.Body);
                Assert.False(after.IsUndoAdvised);
                SaysRouterAndScan(after);
            }
        }

        [Fact]
        public void Offline_after_an_undo_that_skipped_everything_left_gives_another_next_step()
        {
            var run = Runs.Skipping(Runs.Offline(Runs.Of(Runs.Item(ProblemId.UpdateSharing, Outcome.ChangedUnmeasured))), ProblemId.Dns);
            var after = AfterModel.ForUndo(run, Runs.State(Runs.Undo(ProblemId.Dns), _ => false));
            Assert.False(after.IsUndoAdvised);
            Assert.DoesNotContain("되돌리기", after.Body); // 다시 눌러도 같다
            Assert.DoesNotContain("되돌릴 설정은 없", after.Body); // 건너뛴 것이 남아 있다
            SaysRouterAndScan(after);
        }

        [Fact]
        public void Offline_because_the_original_server_is_silent_says_so_without_router_advice()
        {
            var run = Runs.Offline(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured), Runs.Item(ProblemId.AutoTuning, Outcome.ChangedUnmeasured))) with { IsOriginalDnsSilent = true };
            var after = AfterModel.ForUndo(run, Runs.State(Runs.Undo()));
            Assert.Equal((Copy.StillOfflineTitle, false), (after.Title, after.IsUndoAdvised));
            foreach (var part in new[] { "모두 바꾸기 전 값으로", "원래 쓰던 주소 서버가 답하지 않", "다시 검사", "다시 고칠 수" }) Assert.Contains(part, after.Body);
            foreach (var part in new[] { "공유기", "통신사", "되돌리기" }) Assert.DoesNotContain(part, after.Body);
            Assert.All(after.Items, i => Assert.Equal((Copy.UndoneWord, true), (i.Word, i.IsGood)));

            // 남은 것이 있으면 모두 돌아갔다고 하지 않는다
            var failed = run with { Results = new[] { run.Results[0], Runs.Item(ProblemId.AutoTuning, Outcome.Failed) } };
            foreach (var partly in new[] { AfterModel.ForUndo(failed, Runs.State(Runs.Undo(ProblemId.AutoTuning))), AfterModel.ForUndo(run, Runs.State(Runs.Unreadable)) })
            {
                Assert.DoesNotContain("모두", partly.Body);
                Assert.Contains("원래 쓰던 주소 서버", partly.Body);
                Assert.DoesNotContain("공유기", partly.Body);
            }

            // 까닭을 모르면 서버 탓이라고 하지 않는다
            Assert.DoesNotContain("서버", AfterModel.ForUndo(run with { IsOriginalDnsSilent = false }, Runs.State(Runs.Undo())).Body);
        }

        [Fact]
        public void Offline_after_a_fix_that_was_put_back_blames_nothing()
        {
            var after = AfterModel.ForFix(Runs.Offline(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.RolledBack))), Runs.State(Runs.Undo()));
            Assert.DoesNotContain("때문", after.Body);
            Assert.False(after.IsUndoAdvised);
            SaysRouterAndScan(after);
        }

        [Fact]
        public void A_pc_that_was_already_offline_does_not_blame_the_change()
        {
            var run = Runs.Offline(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)), wasOnline: false);
            var after = AfterModel.ForFix(run, Runs.State(Runs.Undo(ProblemId.Dns)));
            Assert.Equal(("아직 인터넷이 안 돼요", false), (after.Title, after.IsUndoAdvised));
            Assert.DoesNotContain("때문", after.Body);
            SaysRouterAndScan(after);
            Assert.Equal("아직 인터넷이 안 돼요", AfterModel.ForUndo(run, Runs.State(Runs.Undo())).Title);
        }

        [Fact]
        public void Every_undo_ends_with_a_next_step()
        {
            foreach (var outcome in new[] { Outcome.ChangedUnmeasured, Outcome.Failed })
                foreach (var file in new[] { Runs.Undo(), Runs.Undo(ProblemId.Dns), Runs.Unreadable })
                    foreach (var ready in new Func<UndoEntry, bool>[] { _ => true, _ => false })
                        foreach (var run in new[] { Runs.Of(Runs.Item(ProblemId.Dns, outcome)), Runs.Offline(Runs.Of(Runs.Item(ProblemId.Dns, outcome))) })
                        {
                            var after = AfterModel.ForUndo(run, Runs.State(file, ready));
                            Assert.True(after.Body?.Contains("다시 검사") == true || after.Body?.Contains("한 번 더") == true, after.Title + ": " + after.Body);
                        }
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
            Assert.Equal((Copy.StillOfflineTitle, Copy.StillOfflineRouter, false, false), (vm.After!.Title, vm.After.Body, vm.HasUndo, vm.After.IsUndoAdvised));
        }

        [Fact]
        public async Task All_failed_is_not_dressed_up()
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Failed), Runs.Item(ProblemId.AutoTuning, Outcome.RolledBack)));
            var vm = await Scanned();
            await Do(vm, vm.Fix);
            Assert.Equal((Screen.AfterFix, "고치지 못했어요"), (vm.Screen, vm.After!.Title));
        }

        /// <summary>되돌리기가 끝나지 못하고 고친 뒤 화면으로 돌아왔는데 단추가 없어졌으면, 그 화면의 글도 단추를 누르라고 하지 않는다.</summary>
        [Theory, InlineData("throws"), InlineData("declined"), InlineData("not saved")]
        public async Task Coming_back_to_the_after_screen_shows_what_can_be_undone_now(string end)
        {
            _doctor.OnFix = (_, __) => Task.FromResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", null, isDead: true)));
            var vm = await Scanned();
            _doctor.Undoable = () => Runs.Undo(ProblemId.Dns);
            await Do(vm, vm.Fix);
            Assert.True(vm.After!.IsUndoAdvised);
            _doctor.Undoable = () => Runs.Undo();
            _doctor.OnUndo = _ => end == "throws" ? throw new InvalidOperationException("boom")
                : Task.FromResult(Runs.Of() with { Declined = end == "declined", UndoSaveFailed = end == "not saved" });
            var shown = new List<string>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Notice) && vm.Notice != null) shown.Add(vm.Notice); };
            await Do(vm, vm.Undo);
            Assert.Single(shown); // 맞지 않는 안내가 잠깐이라도 읽히지 않는다
            Assert.Equal((Screen.AfterFix, false, true, false), (vm.Screen, vm.HasUndo, vm.After!.IsFix, vm.After.IsUndoAdvised));
            Assert.DoesNotContain("되돌리기", vm.After.Body ?? "");
            Assert.DoesNotContain("되돌리기", vm.Notice);
            if (end == "throws") Assert.Contains("다시 검사", vm.Notice);
        }

        [Theory]
        [InlineData(null, true, "84 ms → 응답 없음")]
        [InlineData("10 ms", true, "84 ms → 10 ms, 절반 이상 응답 없음")]
        [InlineData("80 ms", false, "84 ms → 80 ms")]
        public void Details_do_not_show_a_dead_server_as_a_faster_one(string? after, bool isDead, string expected) =>
            Assert.Equal(expected, Copy.Details.Change(Runs.Item(ProblemId.Dns, Outcome.NoChange, "84 ms", after, isDead)));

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

        async Task<MainViewModel> Undone(FixRun run, UndoLoad before, UndoLoad after, Func<UndoEntry, bool>? readyAfter = null)
        {
            _doctor.Undoable = () => before;
            _doctor.IsReady = _ => true;
            _doctor.OnUndo = _ => { _doctor.Undoable = () => after; _doctor.IsReady = readyAfter ?? _doctor.IsReady; return Task.FromResult(run); };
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
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns, ProblemId.UpdateSharing), Runs.Undo(ProblemId.Dns), _ => false);
            Assert.Equal(Copy.UndoIncomplete, vm.After!.Title);
            Assert.DoesNotContain("되돌리기", vm.After.Body); // 건너뛴 것은 다시 눌러도 같다
            Assert.Equal(Copy.UndoSkippedWord, vm.After.Items[1].Word);
            Assert.Contains(reason, vm.After.Items[1].Sentence);
        }

        [Fact]
        public async Task Failed_undo_is_not_called_done()
        {
            var run = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Failed), Runs.Item(ProblemId.AutoTuning, Outcome.Failed));
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning), Runs.Undo(ProblemId.Dns, ProblemId.AutoTuning));
            Assert.Equal(Copy.UndoIncomplete, vm.After!.Title);
            Assert.All(vm.After.Items, i => Assert.Equal((Copy.UndoFailedWord, false), (i.Word, i.IsGood)));
        }

        [Fact]
        public async Task Offline_after_undo_is_said_first()
        {
            var run = Runs.Of(Runs.Item(ProblemId.Dns, Outcome.ChangedUnmeasured)) with { StillOffline = true };
            var vm = await Undone(run, Runs.Undo(ProblemId.Dns), Runs.Undo());
            Assert.Equal((Copy.StillOfflineTitle, Copy.StillOfflineRouter), (vm.After!.Title, vm.After.Body));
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

        /// <summary>권한 창이 떠 있으면 바로 멈추지 못하므로 눌렀다는 것부터 보인다.</summary>
        [Fact]
        public async Task Stopping_is_shown_at_once_while_the_permission_prompt_is_open()
        {
            var prompt = Signal<ElevatedReply>();
            _doctor.OnFindApp = _ => prompt.Task;
            var vm = await Scanned(Reports.AppUsage());
            vm.FindApp.Execute();
            var app = vm.Result!.Advice.Single().App!;
            vm.Cancel.Execute();
            Assert.True(vm.IsBusy);
            Assert.StartsWith("멈추고 있어요", app.Message);
            prompt.SetResult(Apps(null, true));
            await vm.Running;
            Assert.Equal(Copy.AppsStopped, app.Message);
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

        [Theory, InlineData(false), InlineData(true)]
        public async Task Every_copy_is_announced_again(bool isBusy)
        {
            if (isBusy) _copy = _ => throw new InvalidOperationException();
            var vm = await Scanned();
            vm.ShowDetails.Execute();
            vm.CopyResult.Execute();
            var shown = new List<string?>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Notice)) shown.Add(vm.Notice); };
            vm.CopyResult.Execute();
            Assert.Equal(new[] { null, isBusy ? Copy.CopyFailed : Copy.Copied }, shown);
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
            var shown = new List<string?>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Notice)) shown.Add(vm.Notice); };
            vm.OpenLocationSettings.Execute();
            Assert.Equal(new[] { null, Copy.LinkFailed }, shown); // 같은 말이어도 다시 알린다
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
