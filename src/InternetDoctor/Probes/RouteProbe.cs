using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    internal static class RouteProbe
    {
        const string Anchor = "1.1.1.1";
        const int FirstTtl = 2, LastTtl = 8, TimeoutMs = 1000, IntervalMs = 100;

        /// <summary>hops는 TTL 2..8 순서. 게이트웨이 다음에 처음 나오는 공인 IPv4가 통신사 장비다.</summary>
        public static (string? Address, bool Ambiguous) PickIspHop(string gateway, IReadOnlyList<string?> hops)
        {
            bool ambiguous = false;
            foreach (var h in hops)
            {
                if (h == null || !IPAddress.TryParse(h, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) continue;
                if (h == gateway || h == Anchor) continue;
                var b = ip.GetAddressBytes();
                if (b[0] == 127 || (b[0] == 169 && b[1] == 254)) continue;
                if (IsPrivate(b)) { ambiguous = true; continue; }
                return (h, ambiguous);
            }
            return (null, ambiguous);
        }

        static bool IsPrivate(byte[] b) =>
            b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);

        public static Task<PathMeasure> MeasureAsync(string? gateway, CancellationToken ct) =>
            MeasureAsync(gateway, IPAddress.Parse(Anchor),
                new[] { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") }, ct);

        /// <summary>시험용: 앵커, 온라인 확인 대상, 경로 추적 결과를 바꾸고 통신사 장비 시리즈 시작을 알아볼 수 있다.</summary>
        internal static async Task<PathMeasure> MeasureAsync(string? gateway, IPAddress anchor, IReadOnlyList<IPAddress> onlineTargets, CancellationToken ct,
            Func<CancellationToken, Task<IReadOnlyList<string?>>>? trace = null, Action<string>? ispSeriesStarted = null)
        {
            ct.ThrowIfCancellationRequested();
            using (var online = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var onlineTask = CheckOnlineAsync(onlineTargets, online.Token);
                try
                {
                    var hops = await (trace != null ? trace(ct) : TraceAsync(anchor, ct)).ConfigureAwait(false);
                    IPAddress? gw = null;
                    if (gateway != null && IPAddress.TryParse(gateway, out var g)) gw = g;
                    var (isp, ambiguous) = PickIspHop(gw == null ? "" : gateway!, hops);

                    var gwTask = gw == null ? Task.FromResult(new PingStats(0, 0, null)) : SeriesAsync(gw, ct);
                    if (isp != null) ispSeriesStarted?.Invoke(isp);
                    var ispTask = isp == null ? Task.FromResult<PingStats?>(null) : OrNullAsync(SeriesAsync(IPAddress.Parse(isp), ct));
                    var anchorTask = SeriesAsync(anchor, ct);
                    await Task.WhenAll(new Task[] { gwTask, ispTask, anchorTask }).ConfigureAwait(false);
                    bool isOnline = await onlineTask.ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return new PathMeasure(gwTask.Result, ispTask.Result, ambiguous, anchorTask.Result, isOnline);
                }
                catch
                {
                    online.Cancel();
                    try { await onlineTask.ConfigureAwait(false); } catch { }
                    throw;
                }
            }
        }

        static async Task<PingStats?> OrNullAsync(Task<PingStats> series) => await series.ConfigureAwait(false);

        static async Task<bool> CheckOnlineAsync(IReadOnlyList<IPAddress> targets, CancellationToken ct)
        {
            using (var done = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pending = targets.Select(a => TcpConnect.TimeAsync(a, 443, 2000, done.Token)).ToList();
                while (pending.Count > 0)
                {
                    var t = await Task.WhenAny(pending).ConfigureAwait(false);
                    pending.Remove(t);
                    if (t.Result.HasValue) { done.Cancel(); return true; }
                }
                ct.ThrowIfCancellationRequested();
                return false;
            }
        }

        /// <summary>TTL 2..8로 앵커에 하나씩 보내 중간 장비 주소를 모은다. 동시에 보낸다.</summary>
        static async Task<IReadOnlyList<string?>> TraceAsync(IPAddress dest, CancellationToken ct)
        {
            var tasks = Enumerable.Range(FirstTtl, LastTtl - FirstTtl + 1)
                .Select(ttl => PingOnceAsync(dest, ttl, ct, acceptTtlExpired: true)).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return tasks.Select(t => t.Result.Address?.ToString()).ToList();
        }

        /// <summary>100ms 간격으로 50회 보낸다(앞선 응답을 기다리지 않는다).</summary>
        static async Task<PingStats> SeriesAsync(IPAddress target, CancellationToken ct)
        {
            var tasks = new List<Task<(double? Ms, IPAddress? Address)>>();
            for (int i = 0; i < Thresholds.PingCount; i++)
            {
                tasks.Add(PingOnceAsync(target, null, ct, false));
                if (i < Thresholds.PingCount - 1)
                {
                    try { await Task.Delay(IntervalMs, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return PingStats.From(tasks.Select(t => t.Result.Ms).ToList());
        }

        /// <summary>실패는 모두 (null, null). TtlExpired는 acceptTtlExpired일 때만 응답한 장비 주소를 준다.</summary>
        static async Task<(double? Ms, IPAddress? Address)> PingOnceAsync(IPAddress target, int? ttl, CancellationToken ct, bool acceptTtlExpired)
        {
            if (ct.IsCancellationRequested) return (null, null);
            Ping? ping = null;
            try
            {
                ping = new Ping();
                var options = ttl.HasValue ? new PingOptions(ttl.Value, false) : null;
                var send = ping.SendPingAsync(target, TimeoutMs, new byte[32], options);
                // SendAsyncCancel은 부른 스레드를 막으므로 쓰지 않는다. 취소되면 기다리기만 그만두고,
                // 남은 핑은 스스로 끝나게 둔 뒤 그때 정리한다.
                var stop = ProbeTasks.NewSignal();
                using (ct.Register(() => stop.TrySetResult(true)))
                {
                    var first = await Task.WhenAny(send, stop.Task).ConfigureAwait(false);
                    if (first != send)
                    {
                        var abandoned = ping; ping = null;
                        ProbeTasks.AfterCompletion(send, abandoned.Dispose);
                        return (null, null);
                    }
                }
                var reply = send.Result;
                if (reply.Status == IPStatus.Success) return (reply.RoundtripTime, reply.Address);
                if (acceptTtlExpired && reply.Status == IPStatus.TtlExpired) return (null, reply.Address);
                return (null, null);
            }
            catch (Exception) { return (null, null); }
            finally { ping?.Dispose(); }
        }
    }
}
