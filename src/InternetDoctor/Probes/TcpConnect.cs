using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    internal static class TcpConnect
    {
        /// <summary>TCP 연결에 걸린 ms. 실패·시간 초과·취소면 null(취소 여부는 호출자가 ct로 확인한다).</summary>
        public static async Task<double?> TimeAsync(IPAddress address, int port, int timeoutMs, CancellationToken ct)
        {
            TcpClient? client = null;
            try
            {
                client = new TcpClient(address.AddressFamily);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var sw = Stopwatch.StartNew();
                    var connect = client.ConnectAsync(address, port);
                    timeout.CancelAfter(timeoutMs);
                    var stop = ProbeTasks.NewSignal();
                    using (timeout.Token.Register(() => stop.TrySetResult(true)))
                    {
                        var first = await Task.WhenAny(connect, stop.Task).ConfigureAwait(false);
                        if (first != connect)
                        {
                            client.Close(); // net48의 연결 호출은 토큰을 보지 않으므로 소켓을 닫아 끊는다
                            ProbeTasks.Observe(connect);
                            return null;
                        }
                    }
                    if (connect.IsFaulted) { ProbeTasks.Observe(connect); return null; }
                    return sw.Elapsed.TotalMilliseconds;
                }
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                client?.Close();
            }
        }
    }
}
