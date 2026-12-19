using System;
using System.Linq;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;
using static InternetDoctor.Tests.Fixing.FixRig;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>MayHaveChanged는 바뀐 것이 있거나 끝이 불확실할 때만 true다. 화면의 "설정을 바꿨어요" 줄이 여기에 달려 있다.</summary>
    public sealed class FixRunMayHaveChangedTests : IDisposable
    {
        const ProblemId Dns = ProblemId.Dns, Proxy = ProblemId.Proxy, Tuning = ProblemId.AutoTuning, Sharing = ProblemId.UpdateSharing;
        readonly FixRig _rig = new FixRig();
        public void Dispose() => _rig.Dispose();

        static Exception ApplyFailed(bool restored) => new SettingChangeException(restored, new Exception("x"));

        [Fact]
        public async Task A_change_that_was_applied_is_a_change()
        {
            var run = await _rig.Fix(Tuning);
            Assert.True(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_cut_off_reply_is_unsure_so_it_counts()
        {
            _rig.Elevated.Reply = r => r with { Finished = false, Error = "timed out" };
            var run = await _rig.Fix(Dns);
            Assert.Equal(Outcome.Failed, run.Results.Single().Outcome);
            Assert.True(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_failure_that_could_not_be_put_back_is_unsure_so_it_counts()
        {
            _rig.Settings.BeforeApply = op => throw ApplyFailed(false);
            var run = await _rig.Fix(Proxy);
            Assert.Equal(Outcome.Failed, run.Results.Single().Outcome);
            Assert.True(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_failure_that_was_certainly_put_back_is_not_a_change()
        {
            _rig.Settings.BeforeApply = op => throw ApplyFailed(true);
            var run = await _rig.Fix(Tuning, Proxy);
            Assert.All(run.Results, r => Assert.Equal(Outcome.Failed, r.Outcome));
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_certain_rollback_is_not_a_change()
        {
            _rig.Web = _ => Task.FromResult(_rig.Settings.ProxyEnabled);
            var run = await _rig.Fix(Proxy);
            Assert.Equal(Outcome.RolledBack, run.Results.Single().Outcome);
            Assert.False(run.MayHaveChanged);

            using (var other = new FixRig())
            {
                other.Settings.Online = () => other.Settings.Applied.Count == 0;
                var lost = await other.Fix(Dns);
                Assert.Equal(Outcome.RolledBack, lost.Results.Single().Outcome);
                Assert.False(lost.MayHaveChanged);
            }
        }

        [Fact]
        public async Task A_rollback_that_failed_still_counts()
        {
            _rig.Web = _ => Task.FromResult(_rig.Settings.ProxyEnabled);
            int applies = 0;
            _rig.Settings.BeforeApply = op => { if (++applies == 2) throw ApplyFailed(false); };
            var run = await _rig.Fix(Proxy);
            Assert.True(run.MayHaveChanged);
        }

        [Fact]
        public async Task No_plan_is_not_a_change()
        {
            _rig.Settings.Unreadable = true;
            var run = await _rig.Fix(Dns, Proxy, Tuning, Sharing);
            Assert.Equal(4, run.Results.Count);
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task Nothing_chosen_is_not_a_change()
        {
            Assert.False((await _rig.Fix()).MayHaveChanged);
        }

        [Fact]
        public async Task A_declined_prompt_is_not_a_change()
        {
            _rig.Elevated.Decline = true;
            var run = await _rig.Fix(Dns, Tuning);
            Assert.True(run.Declined);
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_failed_save_is_not_a_change()
        {
            _rig.BlockSaving();
            var run = await _rig.Fix(Dns, Proxy);
            Assert.True(run.UndoSaveFailed);
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task An_undo_that_applied_something_is_a_change()
        {
            _rig.AllFixed();
            Assert.True((await _rig.Undo()).MayHaveChanged);
        }

        [Fact]
        public async Task An_undo_with_everything_skipped_is_not_a_change()
        {
            _rig.Store.Save(new[] { Entry(Tuning, "autotuning|disabled", "autotuning|normal") });
            var run = await _rig.Undo();
            Assert.NotEmpty(run.Skipped);
            Assert.Empty(run.Results);
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task An_undo_with_some_skipped_and_some_applied_is_a_change()
        {
            _rig.AllFixed();
            _rig.Settings.AutoTuning = "restricted";
            var run = await _rig.Undo();
            Assert.NotEmpty(run.Skipped);
            Assert.True(run.MayHaveChanged);
        }

        [Fact]
        public async Task A_declined_undo_is_not_a_change()
        {
            _rig.AllFixed();
            _rig.Elevated.Decline = true;
            var run = await _rig.Undo();
            Assert.True(run.Declined);
            Assert.False(run.MayHaveChanged);
        }

        [Fact]
        public async Task An_undo_whose_save_failed_is_not_a_change()
        {
            _rig.AllFixed();
            _rig.BlockSaving();
            var run = await _rig.Undo();
            Assert.True(run.UndoSaveFailed);
            Assert.False(run.MayHaveChanged);
        }
    }
}
