using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Tests.Fixing;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    /// <summary>마지막 결과 파일. 시험은 임시 폴더에만 쓰고, 진짜 %LOCALAPPDATA%와 클립보드는 건드리지 않는다.</summary>
    public class LastReportTests
    {
        static Doctor DoctorFor(FixRig rig, LastReportFile? last) => new Doctor(rig.Probes, rig.Settings, rig.Elevated, rig.Store, ct => rig.Web(ct), last);

        static Task<Report> Scan(Doctor doctor, CancellationToken ct = default(CancellationToken)) =>
            doctor.ScanAsync(() => Task.FromResult(true), new Progress<InternetDoctor.Scanning.ScanStage>(), ct);

        [Fact]
        public async Task A_finished_scan_saves_the_text_next_to_the_undo_file_with_a_BOM()
        {
            using (var rig = new FixRig())
            {
                var last = new LastReportFile(rig.Folder, ReportText.Build);
                var report = await Scan(DoctorFor(rig, last));
                var bytes = File.ReadAllBytes(Path.Combine(rig.Folder, "last-report.txt"));
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
                Assert.Equal(ReportText.Build(report), Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
                Assert.Equal(Path.GetDirectoryName(rig.UndoFile), Path.GetDirectoryName(last.Path));
                Assert.False(File.Exists(last.Path + ".tmp"));
            }
        }

        [Fact]
        public async Task The_next_scan_replaces_the_file_and_leaves_no_temp_file()
        {
            using (var rig = new FixRig())
            {
                var last = new LastReportFile(rig.Folder, ReportText.Build);
                await Scan(DoctorFor(rig, last));
                rig.Probes.Download = _ => 12.3;
                var second = await Scan(DoctorFor(rig, last));
                string text = File.ReadAllText(last.Path, Encoding.UTF8);
                Assert.Equal(ReportText.Build(second), text);
                Assert.Contains("12 Mbps", text);
                Assert.Equal(new[] { "last-report.txt" }, Directory.GetFiles(rig.Folder).Select(Path.GetFileName));
            }
        }

        /// <summary>화면 스레드(메시지를 도는 스레드)에서 부르고, 글을 쓰는 스레드가 그것이 아님을 확인한다.</summary>
        [Fact]
        public Task The_text_is_written_off_the_ui_thread() => WpfThread.Run(async () =>
        {
            using (var rig = new FixRig())
            {
                int uiThread = Thread.CurrentThread.ManagedThreadId, writerThread = -1;
                var last = new LastReportFile(rig.Folder, r => { writerThread = Thread.CurrentThread.ManagedThreadId; return ReportText.Build(r); });
                await Scan(DoctorFor(rig, last));
                Assert.Equal(uiThread, Thread.CurrentThread.ManagedThreadId); // 계속 화면 스레드에서 돌고 있다
                Assert.NotEqual(-1, writerThread);
                Assert.NotEqual(uiThread, writerThread);
            }
        });

        [Fact]
        public async Task A_cancelled_scan_saves_nothing_and_keeps_the_old_file()
        {
            using (var rig = new FixRig())
            {
                var last = new LastReportFile(rig.Folder, ReportText.Build);
                await Scan(DoctorFor(rig, last));
                string before = File.ReadAllText(last.Path, Encoding.UTF8);

                var started = new TaskCompletionSource<bool>();
                rig.Probes.Download = _ => 1;
                rig.Probes.Gate = async (name, ct) =>
                {
                    if (name != "Sites") return;
                    started.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                };
                using (var cts = new CancellationTokenSource())
                {
                    var scan = Scan(DoctorFor(rig, last), cts.Token);
                    await started.Task;
                    cts.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
                }
                Assert.Equal(before, File.ReadAllText(last.Path, Encoding.UTF8));
                Assert.Equal(new[] { "last-report.txt" }, Directory.GetFiles(rig.Folder).Select(Path.GetFileName));
            }
        }

        [Fact]
        public async Task A_cancelled_first_scan_creates_no_file()
        {
            using (var rig = new FixRig())
            {
                var last = new LastReportFile(rig.Folder, ReportText.Build);
                var started = new TaskCompletionSource<bool>();
                rig.Probes.Gate = async (name, ct) =>
                {
                    if (name != "Dns") return;
                    started.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                };
                using (var cts = new CancellationTokenSource())
                {
                    var scan = Scan(DoctorFor(rig, last), cts.Token);
                    await started.Task;
                    cts.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
                }
                Assert.False(File.Exists(last.Path));
            }
        }

        [Fact]
        public async Task A_failed_save_is_silent_and_the_result_screen_still_shows()
        {
            using (var rig = new FixRig())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(rig.Folder)!);
                File.WriteAllText(rig.Folder, "a file where the folder should be"); // 폴더를 만들 수 없다
                try
                {
                    var last = new LastReportFile(rig.Folder, ReportText.Build);
                    Assert.False(last.TrySave(Reports.Healthy()));
                    var vm = Runs.Started(new MainViewModel(DoctorFor(rig, last), (r, c) => ReportText.Build(r, c), _ => { }, _ => { }));
                    vm.Scan.Execute();
                    await vm.Running;
                    Assert.Equal((Screen.Result, null), (vm.Screen, vm.Notice));
                }
                finally { File.Delete(rig.Folder); }
            }
        }

        [Fact]
        public void A_failure_while_writing_leaves_the_earlier_file_whole()
        {
            using (var rig = new FixRig())
            {
                var good = new LastReportFile(rig.Folder, ReportText.Build);
                Assert.True(good.TrySave(Reports.Fixable()));
                string before = File.ReadAllText(good.Path, Encoding.UTF8);

                var failing = new LastReportFile(rig.Folder, _ => throw new InvalidOperationException("boom"));
                Assert.False(failing.TrySave(Reports.Healthy()));
                Assert.Equal(before, File.ReadAllText(good.Path, Encoding.UTF8));
                Assert.Equal(new[] { "last-report.txt" }, Directory.GetFiles(rig.Folder).Select(Path.GetFileName));
            }
        }

        [Fact]
        public void A_locked_file_is_not_replaced_and_reports_failure()
        {
            using (var rig = new FixRig())
            {
                var last = new LastReportFile(rig.Folder, ReportText.Build);
                Assert.True(last.TrySave(Reports.Fixable()));
                string before = File.ReadAllText(last.Path, Encoding.UTF8);
                using (new FileStream(last.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.False(last.TrySave(Reports.Healthy()));
                Assert.Equal(before, File.ReadAllText(last.Path, Encoding.UTF8));
            }
        }
    }
}
