using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class DnsProbeTests
    {
        // 로컬 가짜 DNS 서버: 먼저 틀린 id로 답하고, 그다음 맞는 id로 답한다.
        static async Task<(UdpClient Server, Task Run)> StartFake(bool wrongIdFirst, bool answer)
        {
            var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var run = Task.Run(async () =>
            {
                try
                {
                    var r = await server.ReceiveAsync();
                    if (!answer) return;
                    var reply = (byte[])r.Buffer.Clone();
                    reply[2] |= 0x80;
                    reply[7] = 1;
                    var full = new byte[reply.Length + 16];
                    Array.Copy(reply, full, reply.Length);
                    new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 1, 2, 3, 4 }.CopyTo(full, reply.Length);
                    if (wrongIdFirst)
                    {
                        var bad = (byte[])full.Clone();
                        bad[0] ^= 0xFF;
                        await server.SendAsync(bad, bad.Length, r.RemoteEndPoint);
                    }
                    await server.SendAsync(full, full.Length, r.RemoteEndPoint);
                }
                catch (ObjectDisposedException) { }
            });
            await Task.Yield();
            return (server, run);
        }

        [Fact]
        public async Task Query_ignores_wrong_id_and_accepts_right_one()
        {
            var (server, run) = await StartFake(wrongIdFirst: true, answer: true);
            using (server)
            {
                int port = ((IPEndPoint)server.Client.LocalEndPoint).Port;
                var r = await DnsProbe.QueryAsync(IPAddress.Loopback, port, "example.com", TimeSpan.FromSeconds(2), CancellationToken.None);
                Assert.True(r.Answered);
                Assert.Equal(IPAddress.Parse("1.2.3.4"), r.Address);
                Assert.NotNull(r.Ms);
            }
        }

        [Fact]
        public async Task Query_times_out_when_no_reply()
        {
            var (server, run) = await StartFake(false, answer: false);
            using (server)
            {
                int port = ((IPEndPoint)server.Client.LocalEndPoint).Port;
                var r = await DnsProbe.QueryAsync(IPAddress.Loopback, port, "example.com", TimeSpan.FromMilliseconds(300), CancellationToken.None);
                Assert.False(r.Answered);
                Assert.True(r.TimedOut);
            }
        }

        [Fact]
        public async Task Query_throws_when_cancelled_quickly()
        {
            var (server, run) = await StartFake(false, answer: false);
            using (server)
            {
                int port = ((IPEndPoint)server.Client.LocalEndPoint).Port;
                var cts = new CancellationTokenSource(100);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    DnsProbe.QueryAsync(IPAddress.Loopback, port, "example.com", TimeSpan.FromSeconds(5), cts.Token));
                Assert.True(sw.ElapsedMilliseconds < 2000);
            }
        }

        [Fact]
        public async Task Measure_without_any_dns_server_asks_nothing_from_current()
        {
            var cts = new CancellationTokenSource();
            var cfg = new DnsConfig(new string[0], new string[0], false, false, false);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DnsProbe.MeasureAsync(cfg, cts.Token));
        }

        [Fact]
        public void Pick_candidates_skips_current_and_ipv4_less_when_pc_uses_v6()
        {
            var v4 = new DnsConfig(new[] { "8.8.8.8" }, new string[0], false, false, false);
            Assert.Equal(new[] { "cloudflare", "kt" }, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(DnsProbe.PickCandidates(v4), c => c.Key)));
            var v6 = new DnsConfig(new string[0], new[] { "2606:4700:4700::1111" }, false, false, false);
            Assert.Equal(new[] { "google" }, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(DnsProbe.PickCandidates(v6), c => c.Key)));
        }
    }
}
