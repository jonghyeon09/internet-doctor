using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    internal static class DnsProbe
    {
        const int QueryTimeoutMs = 1000, MaxConsecutiveTimeouts = 5;

        public static readonly IReadOnlyList<string> Names = SiteProbe.Hosts.Concat(new[]
        {
            "www.youtube.com", "www.kakaocorp.com", "github.com", "www.wikipedia.org", "www.apple.com", "www.amazon.com",
        }).ToList();

        internal sealed record QueryResult(bool Answered, bool TimedOut, double? Ms, IPAddress? Address);

        /// <summary>서버가 UDP 53으로 한 번 답하는지. 취소되면 OperationCanceledException.</summary>
        internal static async Task<QueryResult> QueryAsync(IPAddress server, int port, string host, TimeSpan timeout, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var idBytes = new byte[2];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(idBytes);
            ushort id = (ushort)((idBytes[0] << 8) | idBytes[1]);
            var query = DnsPacket.BuildQuery(id, host);

            UdpClient? udp = null;
            try
            {
                udp = new UdpClient(server.AddressFamily);
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var stop = ProbeTasks.NewSignal();
                    limit.CancelAfter(timeout);
                    using (limit.Token.Register(() => stop.TrySetResult(true)))
                    {
                        var sw = Stopwatch.StartNew();
                        udp.Connect(server, port); // 연결된 UDP는 그 서버가 아닌 곳의 패킷을 받지 않는다
                        await udp.SendAsync(query, query.Length).ConfigureAwait(false);
                        while (true)
                        {
                            var receive = udp.ReceiveAsync();
                            var first = await Task.WhenAny(receive, stop.Task).ConfigureAwait(false);
                            if (first != receive)
                            {
                                udp.Close(); // 토큰을 보지 않는 호출이므로 소켓을 닫아 끊는다
                                ProbeTasks.Observe(receive);
                                ct.ThrowIfCancellationRequested();
                                return new QueryResult(false, true, null, null);
                            }
                            var r = receive.Result;
                            var buf = r.Buffer;
                            if (!r.RemoteEndPoint.Address.Equals(server)) continue;
                            if (buf.Length < 2 || buf[0] != (byte)(id >> 8) || buf[1] != (byte)id) continue;
                            if (!DnsPacket.IsAnswer(buf, id)) return new QueryResult(false, false, null, null);
                            return new QueryResult(true, false, sw.Elapsed.TotalMilliseconds, DnsPacket.FirstA(buf, id));
                        }
                    }
                }
            }
            catch (Exception)
            {
                ct.ThrowIfCancellationRequested(); // 취소와 겹친 예외는 취소로 알린다
                return new QueryResult(false, true, null, null);
            }
            finally
            {
                udp?.Close();
            }
        }

        public static async Task<IPAddress?> ResolveAsync(string server, string host, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!IPAddress.TryParse(server, out var ip)) return null;
            var r = await QueryAsync(ip, 53, host, TimeSpan.FromMilliseconds(QueryTimeoutMs), ct).ConfigureAwait(false);
            return r.Address;
        }

        static IPAddress? FirstServer(DnsConfig c)
        {
            foreach (var s in c.V4) if (IPAddress.TryParse(s, out var ip)) return ip;
            foreach (var s in c.V6) if (IPAddress.TryParse(s, out var ip)) return ip;
            return null;
        }

        /// <summary>현재 서버와 겹치는 후보는 빼고, PC가 IPv6 DNS를 쓰면 IPv6 주소가 없는 후보도 뺀다.</summary>
        internal static IReadOnlyList<DnsCandidates.Candidate> PickCandidates(DnsConfig current)
        {
            var mine = new HashSet<IPAddress>(current.V4.Concat(current.V6)
                .Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).Where(ip => ip != null).Select(ip => ip!));
            return DnsCandidates.All
                .Where(c => current.V6.Count == 0 || c.V6.Length > 0)
                .Where(c => !c.V4.Concat(c.V6).Any(a => mine.Contains(IPAddress.Parse(a))))
                .ToList();
        }

        public static Task<DnsMeasure> MeasureAsync(DnsConfig current, CancellationToken ct) => MeasureAsync(current, 53, ct);

        /// <summary>시험용: 포트를 바꿀 수 있다.</summary>
        internal static async Task<DnsMeasure> MeasureAsync(DnsConfig current, int port, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var first = FirstServer(current);
            var cur = first == null
                ? new DnsServerResult("current", 0, 0, null)
                : await AskAllAsync("current", first, port, ct).ConfigureAwait(false);

            bool useV4 = current.V4.Count > 0 || current.V6.Count == 0;
            var results = new List<DnsServerResult>();
            foreach (var c in PickCandidates(current))
            {
                var address = useV4 ? c.V4[0] : c.V6[0];
                results.Add(await AskAllAsync(c.Key, IPAddress.Parse(address), port, ct).ConfigureAwait(false));
            }
            return new DnsMeasure(cur, results);
        }

        /// <summary>이름 10개를 차례로 묻는다. 연속 5번 시간 초과면 멈추고 나머지는 응답 없음으로 센다.</summary>
        static async Task<DnsServerResult> AskAllAsync(string key, IPAddress server, int port, CancellationToken ct)
        {
            var times = new List<double?>();
            int streak = 0;
            foreach (var name in Names)
            {
                if (streak >= MaxConsecutiveTimeouts) break;
                var r = await QueryAsync(server, port, name, TimeSpan.FromMilliseconds(QueryTimeoutMs), ct).ConfigureAwait(false);
                if (r.Answered) { times.Add(r.Ms); streak = 0; }
                else if (r.TimedOut) streak++;
                else streak = 0;
            }
            var stats = PingStats.From(times);
            return new DnsServerResult(key, Names.Count, stats.Received, stats.MedianMs);
        }
    }
}
