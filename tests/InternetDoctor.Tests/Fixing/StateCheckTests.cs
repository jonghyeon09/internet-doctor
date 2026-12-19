using System;
using System.Collections.Generic;
using InternetDoctor.Fixing;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class StateCheckTests
    {
        /// <summary>기다리면 그만큼 시간이 가는 시계. 실제로는 기다리지 않는다.</summary>
        internal static StateCheck Fake()
        {
            var now = TimeSpan.Zero;
            return new StateCheck(() => now, t => now += t);
        }

        [Fact]
        public void Keeps_reading_until_it_matches()
        {
            int reads = 0;
            Fake().Until(() =>
            {
                reads++;
                if (reads == 1) throw new TimeoutException(); // 읽기 실패는 "아직"이다
                return reads == 4;
            });
            Assert.Equal(4, reads);
        }

        [Fact]
        public void Gives_up_after_three_seconds_with_the_last_error()
        {
            int reads = 0;
            Assert.Throws<InvalidOperationException>(() => Fake().Until(() => { reads++; return false; }));
            Assert.Equal(13, reads); // 0초부터 3초까지 0.25초마다

            reads = 0;
            var e = Assert.Throws<TimeoutException>(() => Fake().Until(() => throw new TimeoutException("read " + ++reads)));
            Assert.Equal("read 13", e.Message);
        }

        static (List<string> Steps, SettingChangeException? Error) Change(Func<int, bool> isChanged, bool changeFails = false, bool putBackFails = false, bool restored = true)
        {
            var steps = new List<string>();
            int reads = 0;
            var error = Record.Exception(() => SettingChange.Run(
                () => { steps.Add("change"); if (changeFails) throw new TimeoutException("change"); },
                () => isChanged(++reads),
                () => { steps.Add("put back"); if (putBackFails) throw new TimeoutException("put back"); },
                () => restored, Fake()));
            return (steps, error == null ? null : Assert.IsType<SettingChangeException>(error));
        }

        [Fact]
        public void Value_that_shows_up_late_is_a_success()
        {
            var (steps, error) = Change(read => read == 5);
            Assert.Null(error);
            Assert.Equal(new[] { "change" }, steps);
        }

        [Fact]
        public void Value_that_never_shows_up_is_put_back()
        {
            var (steps, error) = Change(_ => false);
            Assert.Equal(new[] { "change", "put back" }, steps);
            Assert.True(error!.Restored);
            Assert.IsType<InvalidOperationException>(error.InnerException);
        }

        [Fact]
        public void Failure_tells_whether_the_starting_state_is_confirmed()
        {
            var back = Change(_ => true, changeFails: true).Error!;
            Assert.True(back.Restored);
            Assert.Equal("change", Assert.IsType<TimeoutException>(back.InnerException).Message);

            var stuck = Change(_ => true, changeFails: true, putBackFails: true, restored: false).Error!;
            Assert.False(stuck.Restored);
            Assert.Equal("change", stuck.InnerException!.Message);

            // 돌려놓는 명령이 실패했다고 해도 다시 읽은 값이 처음과 같으면 돌아간 것이다
            Assert.True(Change(_ => true, changeFails: true, putBackFails: true).Error!.Restored);
        }

        [Fact]
        public void Failure_before_any_change_leaves_the_starting_state()
        {
            var e = Assert.Throws<SettingChangeException>(() => SettingChange.BeforeAnyChange<int>(() => throw new TimeoutException()));
            Assert.True(e.Restored);
            Assert.IsType<TimeoutException>(e.InnerException);
        }
    }
}
