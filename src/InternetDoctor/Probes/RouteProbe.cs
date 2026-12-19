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
            return (null, false);
        }

        static bool IsPrivate(byte[] b) =>
            b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);

        public static async Task<PathMeasure> MeasureAsync(string? gateway, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var anchor = IPAddress.Parse(Anchor);
            using (var online = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var onlineTask = CheckOnlineAsync(online.Token);
                try
                {
                    var hops = await TraceAsync(anchor, ct).ConfigureAwait(false);
                    IPAddress? gw = null;
                    if (gateway != null && IPAddress.TryParse(gateway, out var g)) gw = g;
                    var (isp, ambiguous) = PickIspHop(gw == null ? "" : gateway!, hops);

                    var gwTask = gw == null ? Task.FromResult(new PingStats(0, 0, null)) : SeriesAsync(gw, ct);
                    var ispTask = isp == null ? Task.FromResult<PingStats?>(null) : SeriesAsync(IPAddress.Parse(isp), ct).ContinueWith(t => (PingStats?)t.Result, TaskContinuationOptions.ExecuteSynchronously);
                    var anchorTask = SeriesAsync(anchor, ct);
                    await Task.WhenAll(gwTask, ispTask, anchorTask).ConfigureAwait(false);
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

        static async Task<bool> CheckOnlineAsync(CancellationToken ct)
        {
            using (var done = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pending = new List<Task<double?>>
                {
                    TcpConnect.TimeAsync(IPAddress.Parse("1.1.1.1"), 443, 2000, done.Token),
                    TcpConnect.TimeAsync(IPAddress.Parse("8.8.8.8"), 443, 2000, done.Token),
                };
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
            try
            {
                using (var ping = new Ping())
                using (ct.Register(() => { try { ping.SendAsyncCancel(); } catch { } }))
                {
                    var options = ttl.HasValue ? new PingOptions(ttl.Value, false) : null;
                    var reply = await ping.SendPingAsync(target, TimeoutMs, new byte[32], options).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success) return (reply.RoundtripTime, reply.Address);
                    if (acceptTtlExpired && reply.Status == IPStatus.TtlExpired) return (null, reply.Address);
                    return (null, null);
                }
            }
            catch (Exception) { return (null, null); }
        }
    }
}
