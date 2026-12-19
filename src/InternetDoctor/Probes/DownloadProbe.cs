using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    internal static class DownloadProbe
    {
        const string Url = "https://speed.cloudflare.com/__down?bytes=50000000";
        const long MaxBytes = 50_000_000;
        static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(4);
        static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);

        /// <summary>200이고 application/octet-stream이며 받은 것이 있을 때만 Mbps. 로그인 페이지 같은 응답은 null.</summary>
        public static double? Interpret(int status, string? contentType, long bytes, TimeSpan elapsed)
        {
            if (!IsDownload(status, contentType)) return null;
            if (bytes <= 0 || elapsed <= TimeSpan.Zero) return null;
            return bytes * 8.0 / 1_000_000 / elapsed.TotalSeconds;
        }

        static bool IsDownload(int status, string? contentType) =>
            status == 200 && string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);

        public static Task<double?> MeasureAsync(CancellationToken ct) => MeasureAsync(Url, ct);

        /// <summary>시험용: 주소를 바꿀 수 있다.</summary>
        internal static async Task<double?> MeasureAsync(string url, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using (var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                using (var client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan })
                using (var headerLimit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    headerLimit.CancelAfter(HeaderTimeout);
                    HttpResponseMessage response;
                    try
                    {
                        response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerLimit.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }

                    using (response)
                    {
                        var sw = Stopwatch.StartNew();
                        int status = (int)response.StatusCode;
                        string? type = response.Content.Headers.ContentType?.MediaType;
                        if (!IsDownload(status, type)) return null; // 로그인 페이지 같은 응답은 본문을 읽지 않는다

                        long total = 0;
                        var reader = ReadAsync(response, v => Interlocked.Exchange(ref total, v), ct);
                        var stop = ProbeTasks.NewSignal();
                        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            limit.CancelAfter(MaxTime);
                            using (limit.Token.Register(() => stop.TrySetResult(true)))
                            {
                                var first = await Task.WhenAny(reader, stop.Task).ConfigureAwait(false);
                                if (first != reader)
                                {
                                    long bytes = Interlocked.Read(ref total);
                                    var elapsed = sw.Elapsed;
                                    response.Dispose(); // 읽기가 토큰을 보지 않을 수 있어 연결을 닫아 끊는다
                                    ProbeTasks.Observe(reader);
                                    ct.ThrowIfCancellationRequested();
                                    return Interpret(status, type, bytes, elapsed);
                                }
                            }
                        }
                        await reader.ConfigureAwait(false); // 중간에 끊기면 예외 → 아래에서 null
                        long done = Interlocked.Read(ref total);
                        return Interpret(status, type, done, sw.Elapsed);
                    }
                }
            }
            catch (Exception)
            {
                ct.ThrowIfCancellationRequested(); // 취소와 겹친 예외는 취소로 알린다
                return null;
            }
        }

        static async Task ReadAsync(HttpResponseMessage response, Func<long, long> report, CancellationToken ct)
        {
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var buffer = new byte[64 * 1024];
                long total = 0;
                while (total < MaxBytes)
                {
                    int n = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    total += n;
                    report(total);
                }
            }
        }
    }
}
