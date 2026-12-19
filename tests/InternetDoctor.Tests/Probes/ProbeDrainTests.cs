using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    [CollectionDefinition("Pings", DisableParallelization = true)]
    public class PingsCollection { }

    [Collection("Pings")]
    public class ProbeDrainTests
    {
        [Fact]
        public async Task Returns_true_immediately_when_nothing_is_pending()
        {
            var sw = Stopwatch.StartNew();
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            Assert.True(sw.ElapsedMilliseconds < 100);
        }

        [Fact]
        public async Task Waits_for_abandoned_work_and_its_cleanup()
        {
            var work = new TaskCompletionSource<bool>();
            bool cleaned = false;
            ProbeTasks.Abandon(work.Task, () => cleaned = true);

            Assert.False(await ProbeTasks.DrainAsync(TimeSpan.FromMilliseconds(50)));
            Assert.False(cleaned);

            work.SetResult(true);
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            Assert.True(cleaned);
        }

        [Fact]
        public async Task Faulted_work_is_cleaned_and_leaves_the_set()
        {
            var work = new TaskCompletionSource<bool>();
            bool cleaned = false;
            ProbeTasks.Abandon(work.Task, () => cleaned = true);
            work.SetException(new InvalidOperationException());
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            Assert.True(cleaned);
        }

        [Fact]
        public async Task Drains_within_ping_timeout_after_route_cancel()
        {
            var silent = IPAddress.Parse("192.0.2.1");
            var cts = new CancellationTokenSource(300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                RouteProbe.MeasureAsync("192.0.2.1", silent, new[] { silent }, cts.Token));
            var sw = Stopwatch.StartNew();
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            Assert.True(sw.ElapsedMilliseconds < 1500, $"drain took {sw.ElapsedMilliseconds} ms");
        }
    }
}
