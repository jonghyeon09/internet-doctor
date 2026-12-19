using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui
{
    /// <summary>Fixing은 고치는 중과 되돌리는 중, AfterFix는 고친 뒤와 되돌린 뒤에 함께 쓴다.</summary>
    internal enum Screen { Start, Scanning, Result, Fixing, AfterFix, Details }

    /// <summary>화면의 상태와 명령. 한 번에 한 가지 일만 한다. 창을 모르고, 한 스레드(화면 스레드)에서만 쓴다.</summary>
    internal sealed class MainViewModel : Observable
    {
        enum Work { None, Scan, Fix, Undo, FindApp }

        readonly IDoctor _doctor;
        readonly Func<Report, bool, string> _reportText;
        readonly Action<string> _copy, _openLink;
        readonly Command[] _commands;

        Work _work;
        CancellationTokenSource? _stop;
        TaskCompletionSource<bool>? _meteredAnswer;
        UndoState _undo = UndoState.Nothing;
        bool _isStarted, _isRemeasuring, _isShuttingDown, _wasDamaged;
        Report? _report;
        FixRun? _fixRun;
        Screen _screen = Screen.Start, _detailsFrom = Screen.Result;
        string? _notice;
        string _scanStatus = "", _workingTitle = "", _workingText = "";
        IReadOnlyList<SegmentItem> _scanSegments = new SegmentItem[0];
        ResultModel? _result;
        AfterModel? _after;
        Func<AfterModel>? _buildAfter;
        DetailsModel? _details;
        AppFinder _app = new AppFinder();

        /// <summary>copy와 openLink는 실패하면 예외를 던져도 된다.</summary>
        public MainViewModel(IDoctor doctor, Func<Report, bool, string> reportText, Action<string> copy, Action<string> openLink)
        {
            _doctor = doctor;
            _reportText = reportText;
            _copy = copy;
            _openLink = openLink;
            Scan = new Command(() => Begin(Work.Scan, ScanAsync), () => IsIdle && Screen != Screen.Details);
            Fix = new Command(() => Begin(Work.Fix, FixAsync), () => IsIdle && Screen == Screen.Result && Chosen().Count > 0);
            Undo = new Command(() => Begin(Work.Undo, UndoAsync), () => IsIdle && HasUndo && Screen != Screen.Details);
            FindApp = new Command(() => Begin(Work.FindApp, FindAppAsync), () => IsIdle && Screen == Screen.Result && Result!.Advice.Any(a => a.App != null));
            Cancel = new Command(CancelWork, () => (_work == Work.Scan || _work == Work.FindApp) && _stop?.IsCancellationRequested == false);
            AcceptMetered = new Command(() => Answer(true), () => IsAskingMetered);
            DeclineMetered = new Command(() => Answer(false), () => IsAskingMetered);
            ShowDetails = new Command(OpenDetails, () => IsIdle && CanShowDetails);
            Back = new Command(() => { Notice = null; Screen = _detailsFrom; }, () => Screen == Screen.Details);
            CopyResult = new Command(() => Tell(Succeeds(() => _copy(_reportText(_report!, SettingsMayHaveChanged))) ? Copy.Copied : Copy.CopyFailed), () => IsIdle && Screen == Screen.Details);
            OpenLocationSettings = new Command(() => Tell(Succeeds(() => _openLink(Links.LocationPrivacy)) ? null : Copy.LinkFailed), () => Screen == Screen.Details);
            _commands = new[] { Scan, Cancel, Fix, Undo, FindApp, AcceptMetered, DeclineMetered, ShowDetails, Back, CopyResult, OpenLocationSettings };
        }

        public Command Scan { get; }
        public Command Cancel { get; }
        public Command Fix { get; }
        public Command Undo { get; }
        public Command FindApp { get; }
        public Command AcceptMetered { get; }
        public Command DeclineMetered { get; }
        public Command ShowDetails { get; }
        public Command Back { get; }
        public Command CopyResult { get; }
        public Command OpenLocationSettings { get; }

        public Screen Screen { get => _screen; private set { if (Set(ref _screen, value)) Refresh(); } }
        public bool IsBusy => _work != Work.None;
        /// <summary>설정을 바꾸는 중에는 닫을 수 없다.</summary>
        public bool CanClose => _work != Work.Fix && _work != Work.Undo;
        /// <summary>지금 화면 위에 보이는 한 줄. 화면을 옮기거나 새 일을 시작하면 없어진다.</summary>
        public string? Notice { get => _notice; private set => Set(ref _notice, value); }

        /// <summary>지금 되돌릴 수 있는 것이 있을 때만 되돌리기를 보인다.</summary>
        public bool HasUndo => _undo.Ready.Count > 0;
        public string UndoText => Copy.UndoAvailable(_undo.Ready.Count);
        /// <summary>망가진 기록은 저장할 때 옆으로 옮겨져 다음에는 멀쩡해 보이므로, 한 번 보았으면 끝날 때까지 알린다.</summary>
        public string? UndoNotice => _undo.File.Unreadable ? Copy.UndoUnreadable
            : !_wasDamaged ? null : HasUndo ? Copy.UndoDamagedSomeLeft : Copy.UndoDamagedNothingLeft;

        /// <summary>네트워크 장치가 빠져 있어 되돌리기가 보이지 않는 까닭. 기록에 문제가 있으면 그 안내가 먼저다.</summary>
        public string? AdapterText => _undo.IsAdapterMissing && UndoNotice == null ? Copy.UndoAdapterMissing : null;
        /// <summary>검사하는 동안 윈도우가 위치 권한을 물어볼 수 있는 PC에서만 있다.</summary>
        public string? LocationText { get; private set; }

        public string ScanStatus { get => _scanStatus; private set => Set(ref _scanStatus, value); }
        public IReadOnlyList<SegmentItem> ScanSegments { get => _scanSegments; private set => Set(ref _scanSegments, value); }
        public bool IsAskingMetered => _meteredAnswer != null;
        public string WorkingTitle { get => _workingTitle; private set => Set(ref _workingTitle, value); }
        public string WorkingText { get => _workingText; private set => Set(ref _workingText, value); }

        public ResultModel? Result { get => _result; private set => Set(ref _result, value); }
        public AfterModel? After { get => _after; private set => Set(ref _after, value); }
        public DetailsModel? Details { get => _details; private set => Set(ref _details, value); }
        /// <summary>검사 뒤에 설정을 바꿨거나 바꿨는지 알 수 없으면 true. 새 검사가 끝나면 지워진다.</summary>
        public bool SettingsMayHaveChanged { get; private set; }
        public bool HasFixes => Result?.Fixes.Count > 0;
        public string FixButtonText => Copy.FixButton(Chosen().Count);
        /// <summary>되돌린 뒤에는 검사 값이 지금과 다르므로 보이지 않는다.</summary>
        public bool CanShowDetails => _report != null && (Screen == Screen.Result || (Screen == Screen.AfterFix && After!.IsFix));

        /// <summary>지금 하는 일. 끝나 있으면 하는 일이 없다. 예외를 내지 않는다.</summary>
        public Task Running { get; private set; } = Task.CompletedTask;

        bool IsIdle => _isStarted && !IsBusy && !_isShuttingDown;

        /// <summary>화면 스레드에서 처음에 한 번 부른다. 되돌리기 기록을 읽기 전에는 아무 명령도 되지 않는다.</summary>
        public Task StartAsync() => Running = StartCoreAsync();

        async Task StartCoreAsync()
        {
            var wifi = Task.Run(HasWifi);
            await ReloadUndoAsync();
            LocationText = await wifi ? Copy.StartLocation : null;
            Raise(nameof(LocationText));
            _isStarted = true;
            Refresh();
        }

        /// <summary>닫아도 되면 true. 안 되면 까닭을 화면에 보인다.</summary>
        public bool TryClose()
        {
            if (!CanClose) Tell(_isRemeasuring ? Copy.CannotCloseMeasuring : Copy.CannotCloseNow);
            return CanClose;
        }

        /// <summary>하던 검사를 취소하고 끝난 뒤, 남은 측정이 끝나기를 기다린다. 이 뒤로는 아무 일도 시작하지 않는다.</summary>
        public async Task ShutdownAsync()
        {
            _isShuttingDown = true;
            if (Cancel.CanExecute()) CancelWork();
            Refresh();
            await Running;
            await _doctor.DrainAsync();
        }

        /// <summary>같은 말이어도 다시 읽히게 지웠다가 쓴다.</summary>
        void Tell(string? notice)
        {
            Notice = null;
            Notice = notice;
        }

        public void ShowUnexpected() => Notice = CanClose ? Copy.Unexpected : Copy.UnexpectedWhileChanging;

        void Begin(Work work, Func<CancellationToken, Task> run) => Running = RunAsync(work, run);

        async Task RunAsync(Work work, Func<CancellationToken, Task> run)
        {
            var from = Screen;
            using (_stop = new CancellationTokenSource())
            {
                var ct = _stop.Token;
                Notice = null;
                SetWork(work);
                try { await run(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    if (work == Work.Fix || work == Work.Undo) SettingsMayHaveChanged = true; // 어디까지 바뀌었는지 모른다
                    if (work == Work.FindApp) _app.End(Copy.AppsStopped);
                    else if (work == Work.Scan) Screen = Screen.Start;
                    else await ReturnAsync(from, Copy.FixStopped);
                }
                catch (Exception)
                {
                    if (work == Work.Fix || work == Work.Undo) SettingsMayHaveChanged = true;
                    if (work == Work.FindApp) _app.End(Copy.AppsNoAnswer);
                    else if (work == Work.Scan) await ReturnAsync(Screen.Start, Copy.Unexpected);
                    else await ReturnAsync(from, Copy.UnexpectedWhileChanging, Copy.UnexpectedNothingToUndo);
                }
                finally
                {
                    _stop = null;
                    SetAnswer(null);
                    SetWork(Work.None);
                }
            }
        }

        /// <param name="nothingToUndo">되돌릴 것이 없을 때 notice 대신 쓸 말.</param>
        async Task ReturnAsync(Screen screen, string notice, string? nothingToUndo = null)
        {
            await ReloadUndoAsync();
            if (screen == Screen.AfterFix) After = _buildAfter!(); // 그사이 되돌릴 수 있는 것이 달라졌을 수 있다
            Screen = screen;
            Notice = HasUndo ? notice : nothingToUndo ?? notice;
        }

        async Task ScanAsync(CancellationToken ct)
        {
            ShowStage(ScanStage.Pc);
            Screen = Screen.Scanning;
            var report = await _doctor.ScanAsync(AskMetered, new StageProgress(ShowStage), ct);
            ct.ThrowIfCancellationRequested();
            await ReloadUndoAsync();
            ct.ThrowIfCancellationRequested();
            _report = report;
            SettingsMayHaveChanged = false;
            _fixRun = null;
            _app = new AppFinder();
            Result = new ResultModel(report, _app, OnSelectionChanged);
            Screen = Screen.Result;
        }

        async Task FixAsync(CancellationToken ct)
        {
            var chosen = Chosen();
            ShowChanging(Copy.FixingBody);
            var run = await _doctor.FixAsync(_report!, chosen, new Progress<ProblemId>(_ => ShowRemeasuring()), ct);
            if (run.Declined || run.UndoSaveFailed)
            {
                await ReturnAsync(Screen.Result, run.Declined ? Copy.FixDeclined : Copy.FixNotSaved);
                return;
            }
            SettingsMayHaveChanged |= run.MayHaveChanged; // 먼저 바뀐 것은 아무것도 바꾸지 않은 일이 지우지 않는다
            await ReloadUndoAsync();
            _fixRun = run;
            ShowAfter(() => AfterModel.ForFix(run, _undo));
        }

        void ShowChanging(string body)
        {
            _isRemeasuring = false;
            WorkingTitle = Copy.ChangingTitle;
            WorkingText = body;
            Screen = Screen.Fixing;
        }

        /// <summary>알림은 늦게 올 수 있으므로 끝난 뒤의 것은 버린다.</summary>
        void ShowRemeasuring()
        {
            if (_isRemeasuring || _work != Work.Fix || Screen != Screen.Fixing) return;
            _isRemeasuring = true;
            WorkingTitle = Copy.RemeasuringTitle;
            WorkingText = Copy.RemeasuringBody;
            if (Notice != null) Notice = Copy.CannotCloseMeasuring;
        }

        async Task UndoAsync(CancellationToken ct)
        {
            var from = Screen;
            ShowChanging(Copy.UndoingBody);
            var run = await _doctor.UndoAsync(ct);
            if (run.Declined || run.UndoSaveFailed)
            {
                await ReturnAsync(from, run.Declined ? Copy.FixDeclined : Copy.FixNotSaved);
                return;
            }
            SettingsMayHaveChanged |= run.MayHaveChanged; // 먼저 바뀐 것은 아무것도 바꾸지 않은 일이 지우지 않는다
            await ReloadUndoAsync();
            ShowAfter(() => AfterModel.ForUndo(run, _undo with { File = _undo.File with { Damaged = _wasDamaged } }));
        }

        /// <summary>닫지 못한다는 안내는 일이 끝나면 맞지 않으므로 지운다.</summary>
        void ShowAfter(Func<AfterModel> build)
        {
            Notice = null;
            _buildAfter = build;
            After = build();
            Screen = Screen.AfterFix;
        }

        async Task FindAppAsync(CancellationToken ct)
        {
            _app.Begin();
            var reply = await _doctor.FindAppAsync(ct);
            ct.ThrowIfCancellationRequested(); // 시작한 뒤에 취소되면 예외 없이 돌아온다
            _app.End(reply);
        }

        void OpenDetails()
        {
            _detailsFrom = Screen;
            Details = new DetailsModel(_report!, Screen == Screen.AfterFix ? _fixRun : null);
            Notice = null;
            Screen = Screen.Details;
        }

        void CancelWork()
        {
            if (_work == Work.Scan) ScanStatus = Copy.Cancelling;
            else _app.Stopping();
            _stop!.Cancel();
            SetAnswer(null);
            Refresh();
        }

        Task<bool> AskMetered()
        {
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            SetAnswer(answer);
            return answer.Task;
        }

        void Answer(bool accept)
        {
            var answer = _meteredAnswer;
            SetAnswer(null);
            answer!.SetResult(accept);
        }

        void SetAnswer(TaskCompletionSource<bool>? answer)
        {
            if (_meteredAnswer == answer) return;
            _meteredAnswer = answer;
            Raise(nameof(IsAskingMetered));
            Refresh();
        }

        /// <summary>판정은 다 잰 뒤에 하므로 재는 동안에는 "확인함"까지만 말한다.</summary>
        void ShowStage(ScanStage stage)
        {
            if (_stop?.IsCancellationRequested == true) return;
            ScanStatus = Copy.Stage(stage);
            const LineKind wait = LineKind.Waiting, now = LineKind.Measuring, done = LineKind.Measured;
            var (first, second, third) = stage switch
            {
                ScanStage.Pc => (now, wait, wait),
                ScanStage.Path => (now, now, wait),
                ScanStage.Recheck => (done, done, done),
                _ => (done, now, now),
            };
            ScanSegments = new[] { Item(Segment.PcRouter, first), Item(Segment.RouterIsp, second), Item(Segment.IspSite, third) };
        }

        static SegmentItem Item(Segment segment, LineKind line) => new SegmentItem(Copy.SegmentName(segment),
            line == LineKind.Waiting ? Copy.Waiting : line == LineKind.Measuring ? Copy.Measuring : Copy.Measured, line);

        IReadOnlyList<ProblemId> Chosen() =>
            Result?.Fixes.Where(f => f.IsChecked).Select(f => f.Id).ToList() ?? (IReadOnlyList<ProblemId>)new ProblemId[0];

        void OnSelectionChanged()
        {
            Raise(nameof(FixButtonText));
            Fix.Refresh();
        }

        bool HasWifi()
        {
            try { return _doctor.HasWifi(); }
            catch (Exception) { return false; }
        }

        UndoState ReadUndo()
        {
            try { return _doctor.LoadUndo(); }
            catch (Exception) { return UndoState.Nothing with { File = new UndoLoad(new UndoEntry[0], false, Unreadable: true) }; }
        }

        /// <summary>파일이 잠겨 있으면 잠깐 기다리고 지금 설정도 읽으므로 화면을 막지 않게 다른 스레드에서 읽는다.</summary>
        async Task ReloadUndoAsync() => Accept(await Task.Run(ReadUndo));

        void Accept(UndoState undo)
        {
            _undo = undo;
            _wasDamaged |= undo.File.Damaged;
            Raise(nameof(HasUndo));
            Raise(nameof(UndoText));
            Raise(nameof(UndoNotice));
            Raise(nameof(AdapterText));
        }

        static bool Succeeds(Action action)
        {
            try { action(); return true; }
            catch (Exception) { return false; }
        }

        void SetWork(Work work)
        {
            _work = work;
            Raise(nameof(IsBusy));
            Raise(nameof(CanClose));
            Refresh();
        }

        void Refresh()
        {
            Raise(nameof(CanShowDetails));
            Raise(nameof(HasFixes));
            Raise(nameof(FixButtonText));
            foreach (var c in _commands) c.Refresh();
        }

        /// <summary>ScanRunner는 부른 스레드에서 단계를 알리므로 바로 그린다(Progress는 늦게 와서 순서가 바뀔 수 있다).</summary>
        sealed class StageProgress : IProgress<ScanStage>
        {
            readonly Action<ScanStage> _show;
            public StageProgress(Action<ScanStage> show) { _show = show; }
            public void Report(ScanStage value) => _show(value);
        }
    }
}
