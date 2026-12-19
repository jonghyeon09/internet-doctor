using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Tests.Fixing;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    /// <summary>화면부터 진짜 검사·고치기 코드까지 이어 본다. 측정, 설정, 권한 쪽만 가짜다.</summary>
    public class DoctorTests
    {
        [Fact]
        public void Undo_for_an_unplugged_adapter_is_reported_as_missing()
        {
            using (var rig = new FixRig())
            {
                Assert.False(Real(rig).LoadUndo().IsAdapterMissing);
                rig.Store.Save(rig.AllFixed());
                Assert.False(Real(rig).LoadUndo().IsAdapterMissing);
                rig.Settings.Dns.Clear();
                var undo = Real(rig).LoadUndo();
                Assert.True(undo.IsAdapterMissing);
                Assert.DoesNotContain(undo.Ready, e => e.Id == ProblemId.Dns);
                Assert.Equal((3, 4), (undo.Ready.Count, undo.File.Entries.Count));
            }
        }

        [Fact]
        public void Wifi_is_asked_from_the_given_source()
        {
            using (var rig = new FixRig())
            {
                Assert.False(Real(rig).HasWifi());
                Assert.True(new Doctor(rig.Probes, rig.Settings, rig.Elevated, rig.Store, ct => rig.Web(ct), hasWifi: () => true).HasWifi());
            }
        }

        static Doctor Real(FixRig rig) => new Doctor(rig.Probes, rig.Settings, rig.Elevated, rig.Store, ct => rig.Web(ct));

        static MainViewModel Open(FixRig rig) => Runs.Started(new MainViewModel(Real(rig), (_, __) => "", _ => { }, _ => { }));

        /// <summary>되돌릴 수 없는 기록은 단추를 만들지 않고, 파일에는 그대로 남는다.</summary>
        [Fact]
        public void Only_entries_that_can_be_undone_now_make_the_offer()
        {
            using (var rig = new FixRig())
            {
                rig.AllFixed();
                Assert.Contains("4개", Open(rig).UndoText);
                rig.Settings.SharingMode = 2;
                rig.Settings.AutoTuning = "disabled";
                var vm = Open(rig);
                Assert.True(vm.HasUndo);
                Assert.Contains("2개", vm.UndoText);
                rig.Settings.ProxyEnabled = true;
                rig.Settings.Dns[FixRig.Id] = FakeSettings.Automatic;
                vm = Open(rig);
                Assert.Equal((false, false), (vm.HasUndo, vm.Undo.CanExecute()));
                Assert.Equal(4, rig.Saved.Count);
            }
        }

        [Fact]
        public async Task Scan_fix_restart_and_undo()
        {
            using (var rig = new FixRig())
            {
                rig.Probes.Dns = _ => rig.Report.Data.Dns with { Current = new DnsServerResult("current", 10, 10, rig.Settings.Dns[FixRig.Id].V4Manual ? 12 : 84.3) };
                var vm = Open(rig);
                Assert.False(vm.HasUndo);
                vm.Scan.Execute();
                await vm.Running;
                Assert.Equal((Screen.Result, 4), (vm.Screen, vm.Result!.Fixes.Count));
                foreach (var f in vm.Result.Fixes) f.IsChecked = f.Id == ProblemId.Dns || f.Id == ProblemId.UpdateSharing;
                vm.Fix.Execute();
                await vm.Running;
                Assert.Equal((Screen.AfterFix, "2개 중 1개가 좋아졌어요", true), (vm.Screen, vm.After!.Title, vm.HasUndo));
                Assert.True(rig.Settings.Dns[FixRig.Id].V4Manual);
                Assert.Equal((0, true), (rig.Settings.SharingMode, rig.Settings.ProxyEnabled)); // 고르지 않은 것은 그대로

                // 프로그램을 껐다 켠 뒤, 하나는 다른 곳에서 바뀌었다
                rig.Settings.SharingMode = 2;
                vm = Open(rig);
                Assert.True(vm.HasUndo);
                vm.Undo.Execute();
                await vm.Running;
                Assert.Equal(Copy.UndoIncomplete, vm.After!.Title);
                Assert.Equal(new[] { Copy.UndoneWord, Copy.UndoSkippedWord }, vm.After.Items.Select(i => i.Word));
                Assert.False(vm.HasUndo); // 남은 것은 지금 되돌릴 수 없다
                Assert.Equal(ProblemId.UpdateSharing, Assert.Single(rig.Saved).Id);
                Assert.Equal((false, 2), (rig.Settings.Dns[FixRig.Id].V4Manual, rig.Settings.SharingMode));
            }
        }

        sealed class Recorder : IElevated
        {
            public readonly List<string[]> Ops = new List<string[]>();
            public Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct)
            {
                Ops.Add(ops.ToArray());
                return Task.FromResult(new ElevatedReply(true, true, new OpResult[0], null, "declined"));
            }
        }

        [Fact]
        public async Task Find_app_sends_one_operation_only()
        {
            using (var rig = new FixRig())
            {
                var elevated = new Recorder();
                var reply = await new Doctor(rig.Probes, rig.Settings, elevated, rig.Store, ct => rig.Web(ct)).FindAppAsync(CancellationToken.None);
                Assert.True(reply?.Declined);
                Assert.Equal(new[] { "app-usage" }, Assert.Single(elevated.Ops));
            }
        }
    }
}
