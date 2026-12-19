using System;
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
            using (var first = SingleInstance.TryStart(_name))
            using (var shown = new ManualResetEventSlim())
            {
                Assert.NotNull(first);
                first!.Listen(shown.Set);
                Assert.False(shown.IsSet);
                Assert.Null(SingleInstance.TryStart(_name));
                Assert.True(shown.Wait(5000));
            }
        }

        [Fact]
        public void A_request_before_the_window_is_ready_is_not_lost()
        {
            using (var first = SingleInstance.TryStart(_name))
            using (var shown = new ManualResetEventSlim())
            {
                Assert.Null(SingleInstance.TryStart(_name));
                first!.Listen(shown.Set);
                Assert.True(shown.Wait(5000));
            }
        }

        [Fact]
        public void A_closed_app_can_be_started_again()
        {
            SingleInstance.TryStart(_name)!.Dispose();
            using (var next = SingleInstance.TryStart(_name)) Assert.NotNull(next);
        }
    }
}
