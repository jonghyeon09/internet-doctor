using System;
using System.Security.AccessControl;
using System.Threading;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    public class SingleInstanceTests
    {
        readonly string _name = @"Local\idt-" + Guid.NewGuid().ToString("N");

        [Fact]
        public void Second_start_wakes_the_first_instead_of_opening()
        {
            using (var first = SingleInstance.TryStart(_name, out _))
            using (var shown = new ManualResetEventSlim())
            {
                Assert.NotNull(first);
                first!.Listen(shown.Set);
                Assert.False(shown.IsSet);
                Assert.Null(SingleInstance.TryStart(_name, out _));
                Assert.True(shown.Wait(5000));
            }
        }

        [Fact]
        public void A_request_before_the_window_is_ready_is_not_lost()
        {
            using (var first = SingleInstance.TryStart(_name, out _))
            using (var shown = new ManualResetEventSlim())
            {
                Assert.Null(SingleInstance.TryStart(_name, out _));
                first!.Listen(shown.Set);
                Assert.True(shown.Wait(5000));
            }
        }

        /// <summary>다른 권한으로 열려 있어 부르지 못할 때.</summary>
        [Fact]
        public void An_app_that_cannot_be_woken_is_still_reported_as_open()
        {
            using (var user = System.Security.Principal.WindowsIdentity.GetCurrent())
            {
                var closed = new EventWaitHandleSecurity();
                closed.AddAccessRule(new EventWaitHandleAccessRule(user.User!, EventWaitHandleRights.FullControl, AccessControlType.Deny));
                using (new EventWaitHandle(false, EventResetMode.AutoReset, _name, out _, closed))
                {
                    Assert.Null(SingleInstance.TryStart(_name, out bool isUnreachable));
                    Assert.True(isUnreachable);
                }
            }
        }

        [Fact]
        public void Other_problems_are_not_called_already_open()
        {
            using (new Mutex(false, _name)) // 같은 이름의 다른 물건
                Assert.Throws<WaitHandleCannotBeOpenedException>(() => SingleInstance.TryStart(_name, out _));
        }

        [Fact]
        public void A_running_app_that_was_woken_is_not_unreachable()
        {
            using (SingleInstance.TryStart(_name, out _))
            {
                Assert.Null(SingleInstance.TryStart(_name, out bool isUnreachable));
                Assert.False(isUnreachable);
            }
        }

        [Fact]
        public void A_closed_app_can_be_started_again()
        {
            SingleInstance.TryStart(_name, out _)!.Dispose();
            using (var next = SingleInstance.TryStart(_name, out _)) Assert.NotNull(next);
        }
    }
}
