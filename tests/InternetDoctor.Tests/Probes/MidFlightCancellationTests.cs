using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    /// <summary>실행 도중 취소: OperationCanceledException이 나오고, Cancel() 호출이 막히지 않는다. 인터넷은 쓰지 않는다.</summary>
    [Collection("Pings")]
    public class MidFlightCancellationTests
    {
        // 문서용 주소(TEST-NET-1): 아무도 답하지 않는다
        static readonly IPAddress Silent = IPAddress.Parse("192.0.2.1");

        static async Task CancelAfterAsync(CancellationTokenSource cts, int ms)
        {
            await Task.Delay(ms);
            var sw = Stopwatch.StartNew();
            cts.Cancel();
            Assert.True(sw.ElapsedMilliseconds < 200, $"Cancel() took {sw.ElapsedMilliseconds} ms");
        }

        [Fact]
        public async Task Route()
        {
            var cts = new CancellationTokenSource();
            var run = RouteProbe.MeasureAsync("192.0.2.1", Silent, new[] { Silent }, cts.Token);
            var cancel = CancelAfterAsync(cts, 300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            await cancel;
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
        }

        [Fact]
        public async Task Route_cancelled_during_isp_series_is_not_aggregate()
        {
            // 추적 결과를 주입해 통신사 장비(응답 없는 192.0.2.1)의 시리즈가 실제로 돌게 한다
            string? started = null;
            var cts = new CancellationTokenSource();
            Task<IReadOnlyList<string?>> Trace(CancellationToken _) =>
                Task.FromResult<IReadOnlyList<string?>>(new string?[] { null, "192.0.2.1", null });
            var run = RouteProbe.MeasureAsync("127.0.0.1", Silent, new[] { Silent }, cts.Token, Trace, h => started = h);
            var cancel = CancelAfterAsync(cts, 500);
            var ex = await Record.ExceptionAsync(() => run);
            await cancel;
            // 취소로 버려진 핑이 끝나기 전에 시험 호스트가 끝나면 네이티브 콜백 때문에 프로세스가 죽는다
            Assert.True(await ProbeTasks.DrainAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal("192.0.2.1", started);
            Assert.IsAssignableFrom<OperationCanceledException>(ex);
            Assert.IsNotType<AggregateException>(ex);
        }

        [Fact]
        public async Task Sites()
        {
            var cts = new CancellationTokenSource();
            var run = SiteProbe.MeasureAsync(new[] { "192.0.2.1" }, cts.Token);
            var cancel = CancelAfterAsync(cts, 300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            await cancel;
        }

        [Fact]
        public async Task Dns()
        {
            using (var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                int port = ((IPEndPoint)silent.Client.LocalEndPoint).Port;
                var cfg = new DnsConfig(new[] { "127.0.0.1" }, new string[0], false, false, false);
                var cts = new CancellationTokenSource();
                var run = DnsProbe.MeasureAsync(cfg, port, cts.Token);
                var cancel = CancelAfterAsync(cts, 300);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                await cancel;
            }
        }

        // 헤더만 보내고 본문은 보내지 않는 로컬 서버
        static (TcpListener Listener, string Url) StallingServer(string contentType)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            Task.Run(async () =>
            {
                try
                {
                    var c = await l.AcceptTcpClientAsync();
                    var s = c.GetStream();
                    var buf = new byte[4096];
                    await s.ReadAsync(buf, 0, buf.Length);
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + contentType + "\r\nContent-Length: 50000000\r\n\r\n");
                    await s.WriteAsync(head, 0, head.Length);
                    await s.WriteAsync(new byte[100000], 0, 100000);
                    await Task.Delay(30000);
                }
                catch (Exception) { }
            });
            return (l, "http://127.0.0.1:" + ((IPEndPoint)l.LocalEndpoint).Port + "/");
        }

        [Fact]
        public async Task Download()
        {
            var (l, url) = StallingServer("application/octet-stream");
            try
            {
                var cts = new CancellationTokenSource();
                var run = DownloadProbe.MeasureAsync(url, cts.Token);
                var cancel = CancelAfterAsync(cts, 500);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                await cancel;
            }
            finally { l.Stop(); }
        }

        [Fact]
        public async Task Download_stops_at_four_seconds_and_uses_bytes_so_far()
        {
            var (l, url) = StallingServer("application/octet-stream");
            try
            {
                var sw = Stopwatch.StartNew();
                var mbps = await DownloadProbe.MeasureAsync(url, CancellationToken.None);
                Assert.NotNull(mbps);
                Assert.InRange(sw.ElapsedMilliseconds, 3500, 6000);
            }
            finally { l.Stop(); }
        }

        [Fact]
        public async Task Download_login_page_is_null_without_reading_body()
        {
            var (l, url) = StallingServer("text/html");
            try
            {
                var sw = Stopwatch.StartNew();
                Assert.Null(await DownloadProbe.MeasureAsync(url, CancellationToken.None));
                Assert.True(sw.ElapsedMilliseconds < 2000, "waited for the body of a non-download response");
            }
            finally { l.Stop(); }
        }
    }
}
