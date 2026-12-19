using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    internal static class SiteProbe
    {
        public static readonly IReadOnlyList<string> Hosts =
            new[] { "www.naver.com", "www.daum.net", "www.google.com", "www.microsoft.com" };

        const int Attempts = 3, ConnectTimeoutMs = 2000, ResolveTimeoutMs = 3000;

        public static Task<IReadOnlyList<SiteMeasure>> MeasureAsync(CancellationToken ct) => MeasureAsync(Hosts, ct);

        /// <summary>시험용: 사이트 목록을 바꿀 수 있다.</summary>
        internal static async Task<IReadOnlyList<SiteMeasure>> MeasureAsync(IReadOnlyList<string> hosts, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var tasks = hosts.Select(h => MeasureHostAsync(h, ct)).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return tasks.Select(t => t.Result).ToList();
        }

        /// <summary>이름 풀이 시간은 빼고 443 TCP 연결 시간만 잰다. 3번 중 2번 이상 성공해야 중앙값을 낸다
        /// (한 번만 붙은 불안정한 사이트가 빠른 것으로 보이지 않게 하려는 의도된 규칙).</summary>
        static async Task<SiteMeasure> MeasureHostAsync(string host, CancellationToken ct)
        {
            var address = await ResolveAsync(host, ct).ConfigureAwait(false);
            if (address == null) return new SiteMeasure(host, null);
            var ok = new List<double?>();
            for (int i = 0; i < Attempts; i++)
            {
                var ms = await TcpConnect.TimeAsync(address, 443, ConnectTimeoutMs, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (ms.HasValue) ok.Add(ms);
            }
            var stats = PingStats.From(ok);
            return new SiteMeasure(host, stats.Received >= 2 ? stats.MedianMs : null);
        }

        static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
        {
            IPAddress[] found = new IPAddress[0];
            try
            {
                var lookup = Dns.GetHostAddressesAsync(host);
                var stop = ProbeTasks.NewSignal();
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(ResolveTimeoutMs);
                    using (limit.Token.Register(() => stop.TrySetResult(true)))
                    {
                        var first = await Task.WhenAny(lookup, stop.Task).ConfigureAwait(false);
                        if (first == lookup && !lookup.IsFaulted) found = lookup.Result;
                        else ProbeTasks.Observe(lookup);
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();

            var v4 = found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (v4 != null) return v4;
            if (found.Length > 0) return found[0];

            // 지금 DNS가 실패하면 후보 DNS로 주소를 얻는다
            foreach (var c in DnsCandidates.All)
            {
                var ip = await DnsProbe.ResolveAsync(c.V4[0], host, ct).ConfigureAwait(false);
                if (ip != null) return ip;
            }
            return null;
        }
    }
}
