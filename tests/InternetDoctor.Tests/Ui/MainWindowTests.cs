using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Tests.Fixing;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class MainWindowTests
    {
        static MainViewModel Model(IDoctor doctor)
        {
            return Runs.Started(new MainViewModel(doctor, (_, __) => "", _ => { }, _ => { }));
        }

        static async Task Close(MainWindow window)
        {
            var closed = new TaskCompletionSource<bool>();
            window.Closed += (_, __) => closed.TrySetResult(true);
            window.Close();
            Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(5000)));
        }

        static string NameOf(UIElement e) => UIElementAutomationPeer.CreatePeerForElement(e).GetName();

        /// <summary>Tab으로 그 글자의 단추나 상자까지 간다. 한 바퀴 안에 닿지 못하면 실패다.</summary>
        static void TabTo(Window window, string name)
        {
            for (int i = 0; i < 30; i++)
            {
                WpfThread.Press(window, Key.Tab);
                if (Keyboard.FocusedElement is ButtonBase b && NameOf(b) == name) return;
            }
            Assert.Fail($"Tab never reached '{name}'");
        }

        [Fact]
        public Task Tab_space_and_enter_are_enough_from_scan_to_undo() => WpfThread.Run(async () =>
        {
            using (var rig = new FixRig())
            {
                rig.Probes.Dns = _ => rig.Report.Data.Dns with { Current = new DnsServerResult("current", 10, 10, rig.Settings.Dns[FixRig.Id].V4Manual ? 12 : 84.3) };
                var vm = Model(new Doctor(rig.Probes, rig.Settings, rig.Elevated, rig.Store, ct => rig.Web(ct)));
                var window = WpfThread.Show(vm);
                WpfThread.TakeKeys(window);
                await WpfThread.Settle();
                TabTo(window, Copy.ScanButton);
                WpfThread.Press(window, Key.Enter);
                await vm.Running;
                await WpfThread.Settle();
                Assert.Equal(Screen.Result, vm.Screen);
                Assert.Equal(vm.Result!.Headline, NameOf((UIElement)Keyboard.FocusedElement)); // 새 화면의 제목부터 읽는다

                TabTo(window, vm.Result.Fixes[1].Title);
                WpfThread.Press(window, Key.Space);
                Assert.False(vm.Result.Fixes[1].IsChecked);
                TabTo(window, Copy.FixButton(3));
                WpfThread.Press(window, Key.Enter);
                await vm.Running;
                await WpfThread.Settle();
                Assert.Equal((Screen.AfterFix, true), (vm.Screen, vm.HasUndo));

                TabTo(window, Copy.UndoButton);
                WpfThread.Press(window, Key.Space);
                await vm.Running;
                await WpfThread.Settle();
                Assert.Equal(Copy.AllUndone, vm.After!.Title);
                Assert.False(rig.Settings.Dns[FixRig.Id].V4Manual);
                await Close(window);
            }
        });

        sealed class Errors : TraceListener
        {
            public readonly List<string> Lines = new List<string>();
            public override void Write(string message) => Lines.Add(message);
            public override void WriteLine(string message) => Lines.Add(message);
        }

        static void CheckScreen(MainWindow window, string state)
        {
            foreach (var control in WpfThread.Visible<ButtonBase>(window).Where(c => c.Focusable && c.TemplatedParent == null))
            {
                Assert.False(string.IsNullOrWhiteSpace(NameOf(control)), state);
                Assert.True(control.FocusVisualStyle != null, state);
            }
            foreach (var text in WpfThread.Visible<TextBlock>(window))
            {
                Assert.DoesNotContain('\u2060', NameOf(text)); // 줄바꿈용 글자는 읽어 주지 않는다
                // 잘린 글이 없다: 그린 크기가 자리보다 크지 않다
                text.Measure(new Size(text.ActualWidth + Math.Max(0, text.Margin.Left + text.Margin.Right), double.PositiveInfinity));
                Assert.True(text.DesiredSize.Height <= text.ActualHeight + text.Margin.Top + text.Margin.Bottom + 1, $"{state}: {NameOf(text)}");
            }
            Assert.True(WpfThread.Visible<Button>(window).Count(b => b.Background == Application.Current.Resources["Go"]) <= 1, state + ": more than one primary button");
        }

        [Fact]
        public Task Every_result_is_shown_whole_named_and_without_binding_errors() => WpfThread.Run(async () =>
        {
            var errors = new Errors();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            try
            {
                foreach (var report in Reports.All())
                {
                    var doctor = new StubDoctor { OnScan = (_, __, ___) => Task.FromResult(report), Undoable = () => Runs.Undo(ProblemId.Dns) with { Damaged = true } };
                    doctor.OnFix = (chosen, _) => Task.FromResult(Runs.Of(chosen.Select(id => Runs.Item(id, Outcome.NoChange, "10 ms", "90 ms")).ToArray()));
                    var vm = Model(doctor);
                    var window = WpfThread.Show(vm);
                    (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                    await WpfThread.Settle();
                    CheckScreen(window, "start");
                    vm.Scan.Execute();
                    await vm.Running;
                    await WpfThread.Settle();
                    CheckScreen(window, vm.Result!.Headline);
                    var spoken = WpfThread.Visible<TextBlock>(window).Select(NameOf).ToList();
                    Assert.All(vm.Result.Segments, s => Assert.Contains(s.SpokenName, spoken));
                    if (vm.Fix.CanExecute())
                    {
                        vm.Fix.Execute();
                        await vm.Running;
                        await WpfThread.Settle();
                        CheckScreen(window, "after fix");
                    }
                    vm.ShowDetails.Execute();
                    await WpfThread.Settle();
                    CheckScreen(window, "details");
                    await Close(window);
                }
            }
            finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }
            Assert.Empty(errors.Lines);
        });

        /// <summary>지도를 창 높이에 맞춰 늘리므로, 다 들어가는데도 스크롤 막대가 남지 않는지 본다.</summary>
        [Theory, InlineData(true), InlineData(false)]
        public Task The_scroll_bar_is_there_only_when_there_is_more_to_see(bool hasUndo) => WpfThread.Run(async () =>
        {
            foreach (var report in Reports.All())
            {
                var vm = Model(new StubDoctor { OnScan = (_, __, ___) => Task.FromResult(report), Undoable = () => hasUndo ? Runs.Undo(ProblemId.Dns) : Runs.Undo() });
                var window = WpfThread.Show(vm);
                await WpfThread.Settle();
                void Check(string state)
                {
                    var body = WpfThread.Visible<ScrollViewer>(window).Single();
                    Assert.True((body.ScrollableHeight > 0) == (body.ComputedVerticalScrollBarVisibility == Visibility.Visible),
                        $"{state}: extent {body.ExtentHeight}, viewport {body.ViewportHeight}, min {((FrameworkElement)body.Content).MinHeight}");
                }
                Check("start");
                vm.Scan.Execute();
                await vm.Running;
                await WpfThread.Settle();
                Check(vm.Result!.Headline);
                await Close(window);
            }
        });

        [Theory, InlineData(true), InlineData(false)]
        public Task Start_screen_shows_each_line_only_when_it_applies(bool applies) => WpfThread.Run(async () =>
        {
            var vm = Model(new StubDoctor { Wifi = () => applies, IsAdapterMissing = applies, Undoable = () => Runs.Undo(ProblemId.Dns), IsReady = _ => false });
            var window = WpfThread.Show(vm);
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            await WpfThread.Settle();
            CheckScreen(window, "start");
            var spoken = WpfThread.Visible<TextBlock>(window).Select(NameOf).ToList();
            foreach (var line in new[] { Copy.StartLocation, Copy.UndoAdapterMissing }) Assert.Equal(applies, spoken.Contains(line));
            Assert.DoesNotContain("", spoken);
            Assert.DoesNotContain(WpfThread.Visible<Button>(window), b => NameOf(b) == Copy.UndoButton);
            await Close(window);
        });

        [Fact]
        public Task Status_messages_are_live_regions() => WpfThread.Run(async () =>
        {
            var hold = new TaskCompletionSource<Report>();
            var vm = Model(new StubDoctor { OnScan = (_, __, ___) => hold.Task });
            var window = WpfThread.Show(vm);
            vm.Scan.Execute();
            await WpfThread.Settle();
            var status = WpfThread.Visible<LiveText>(window).Single(t => NameOf(t) == vm.ScanStatus);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            vm.Cancel.Execute();
            hold.SetResult(Reports.Healthy());
            await vm.Running;
            await Close(window);
        });

        [Fact]
        public Task Page_keys_scroll_wherever_the_focus_is() => WpfThread.Run(async () =>
        {
            var vm = Model(new StubDoctor());
            var window = WpfThread.Show(vm);
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            WpfThread.TakeKeys(window);
            vm.Scan.Execute();
            await vm.Running;
            vm.ShowDetails.Execute();
            await WpfThread.Settle();
            var body = WpfThread.Visible<ScrollViewer>(window).Single();
            Assert.True(body.ScrollableHeight > body.ViewportHeight);
            TabTo(window, Copy.CopyButton);
            async Task<double> After(Key key)
            {
                WpfThread.Press(window, key);
                await WpfThread.Settle();
                Assert.Equal(Copy.CopyButton, NameOf((UIElement)Keyboard.FocusedElement)); // 초점은 그대로
                return body.VerticalOffset;
            }
            double first = await After(Key.PageDown);
            Assert.True(first > 0, "PageDown");
            Assert.Equal(body.ScrollableHeight, await After(Key.End), 1);
            Assert.True(await After(Key.PageUp) < body.ScrollableHeight, "PageUp");
            Assert.Equal(0, await After(Key.Home), 1);
            await Close(window);
        });

        [Fact]
        public Task Checkboxes_read_their_cautions_too() => WpfThread.Run(async () =>
        {
            var vm = Model(new StubDoctor { OnScan = (_, __, ___) => Task.FromResult(Reports.Laptop()) });
            var window = WpfThread.Show(vm);
            vm.Scan.Execute();
            await vm.Running;
            await WpfThread.Settle();
            string help = UIElementAutomationPeer.CreatePeerForElement(WpfThread.Visible<CheckBox>(window).First()).GetHelpText();
            Assert.Contains(vm.Result!.Fixes[0].Body, help);
            Assert.Contains(Copy.LaptopAddressServer, help);
            await Close(window);
        });

        /// <summary>검사 중에 다른 프로그램을 쓰고 있으면 화면이 바뀌어도 앞으로 나서지 않는다.</summary>
        [Fact]
        public Task Changing_screens_never_takes_the_focus_from_another_program() => WpfThread.Run(async () =>
        {
            var vm = Model(new StubDoctor());
            var window = WpfThread.Show(vm);
            await WpfThread.Settle();
            Assert.False(WpfThread.IsActive(window), "shown");
            var scan = WpfThread.Visible<Button>(window).Single(b => NameOf(b) == Copy.ScanButton);
            ((System.Windows.Automation.Provider.IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(scan).GetPattern(PatternInterface.Invoke)).Invoke();
            await WpfThread.Settle();
            await vm.Running;
            await WpfThread.Settle();
            Assert.Equal(Screen.Result, vm.Screen);
            Assert.False(WpfThread.IsActive(window), "result");
            vm.ShowDetails.Execute();
            await WpfThread.Settle();
            Assert.False(WpfThread.IsActive(window), "details");
            WpfThread.TakeKeys(window);
            await WpfThread.Settle();
            Assert.True(WpfThread.IsActive(window));
            Assert.Equal(Copy.Details.Title, NameOf((UIElement)Keyboard.FocusedElement)); // 돌아오면 지금 화면의 제목부터
            await Close(window);
        });

        [Fact]
        public Task Closing_during_a_scan_hides_at_once_and_ends_after_the_scan_stopped() => WpfThread.Run(async () =>
        {
            var stopped = new TaskCompletionSource<bool>();
            var doctor = new StubDoctor { OnScan = async (_, __, ct) => { try { await Task.Delay(Timeout.Infinite, ct); } finally { await stopped.Task; } return Reports.Healthy(); } };
            var vm = Model(doctor);
            int released = 0;
            bool isClosed = false;
            var window = WpfThread.Show(vm, () => released++);
            window.Closed += (_, __) => isClosed = true;
            vm.Scan.Execute();
            window.Close();
            await WpfThread.Settle();
            Assert.Equal((false, false, 1), (window.IsVisible, isClosed, released));
            window.Close(); // 두 번 눌러도 한 번만 닫는다
            await WpfThread.Settle();
            Assert.Equal((false, 1), (isClosed, released));
            stopped.SetResult(true);
            await vm.Running;
            for (int i = 0; i < 50 && !isClosed; i++) await Task.Delay(20);
            Assert.True(isClosed);
            Assert.Equal("drain", doctor.Calls.Last());
        });

        [Fact]
        public Task Closing_during_the_first_undo_read_waits_for_it_and_starts_nothing() => WpfThread.Run(async () =>
        {
            using (var gate = new ManualResetEventSlim())
            {
                var doctor = new StubDoctor { Undoable = () => { gate.Wait(10000); return Runs.Undo(ProblemId.Dns); } };
                var vm = new MainViewModel(doctor, (_, __) => "", _ => { }, _ => { });
                bool isClosed = false;
                var window = WpfThread.Show(vm);
                window.Closed += (_, __) => isClosed = true;
                var starting = vm.StartAsync();
                window.Close();
                await WpfThread.Settle();
                Assert.Equal((false, false, false), (window.IsVisible, isClosed, starting.IsCompleted));
                gate.Set();
                for (int i = 0; i < 100 && !isClosed; i++) await Task.Delay(20);
                Assert.True(isClosed);
                Assert.Equal(new[] { "load", "drain" }, doctor.Calls);
                Assert.Equal((false, false), (vm.Scan.CanExecute(), vm.Undo.CanExecute()));
            }
        });

        [Fact]
        public Task The_window_refuses_to_close_while_settings_change() => WpfThread.Run(async () =>
        {
            var fixing = new TaskCompletionSource<FixRun>();
            var vm = Model(new StubDoctor { OnFix = (_, __) => fixing.Task });
            var window = WpfThread.Show(vm);
            vm.Scan.Execute();
            await vm.Running;
            vm.Fix.Execute();
            window.Close();
            await WpfThread.Settle();
            Assert.True(window.IsVisible);
            Assert.Contains(WpfThread.Visible<LiveText>(window), t => NameOf(t) == Copy.CannotCloseNow);
            fixing.SetResult(Runs.Of(Runs.Item(ProblemId.Dns, Outcome.Improved)));
            await vm.Running;
            await Close(window);
        });

        [Fact]
        public void Korean_words_stay_whole_and_can_break_at_spaces() =>
            Assert.Equal("바\u2060꿔\u2060요 5GHz\u2060로 a b", Words.Join("바꿔요 5GHz로 a b"));
    }
}
