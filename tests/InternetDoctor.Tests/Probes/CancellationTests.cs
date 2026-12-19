using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class CancellationTests
    {
        static CancellationToken Cancelled() { var c = new CancellationTokenSource(); c.Cancel(); return c.Token; }

        [Fact] public Task Route() => Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => RouteProbe.MeasureAsync("192.168.0.1", Cancelled()));
        [Fact] public Task Sites() => Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => SiteProbe.MeasureAsync(Cancelled()));
        [Fact] public Task Download() => Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => DownloadProbe.MeasureAsync(Cancelled()));
    }
}
