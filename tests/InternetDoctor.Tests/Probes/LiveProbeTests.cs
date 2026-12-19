using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;
using Xunit.Abstractions;

namespace InternetDoctor.Tests.Probes
{
    /// <summary>실제 연결 확인. 주소는 출력하지 않고 개수와 범위만 확인한다.</summary>
    [Trait("Category", "Live")]
    public class LiveProbeTests
    {
        readonly ITestOutputHelper _out;
        public LiveProbeTests(ITestOutputHelper o) { _out = o; }

        static (string? Gateway, DnsConfig Dns) ReadNic()
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                var p = nic.GetIPProperties();
                var gw = p.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                if (gw == null) continue;
                var dns = p.DnsAddresses;
                return (gw.Address.ToString(),
                    new DnsConfig(
                        dns.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList(),
                        dns.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal).Select(a => a.ToString()).ToList(),
                        false, false, false));
            }
            return (null, new DnsConfig(new string[0], new string[0], false, false, false));
        }

        [Fact]
        public async Task Path()
        {
            var (gw, _) = ReadNic();
            var m = await RouteProbe.MeasureAsync(gw, CancellationToken.None);
            _out.WriteLine($"gateway {m.Gateway.Received}/{m.Gateway.Sent} isp {(m.IspHop == null ? "none" : m.IspHop.Received + "/" + m.IspHop.Sent)} ambiguous {m.HopsAmbiguous} anchor {m.Anchor.Received}/{m.Anchor.Sent} online {m.Online}");
            Assert.Equal(gw == null ? 0 : Thresholds.PingCount, m.Gateway.Sent);
            Assert.InRange(m.Gateway.Received, 0, m.Gateway.Sent);
            Assert.Equal(Thresholds.PingCount, m.Anchor.Sent);
            Assert.InRange(m.Anchor.Received, 0, 50);
            if (m.IspHop != null) Assert.Equal(Thresholds.PingCount, m.IspHop.Sent);
        }

        [Fact]
        public async Task Download()
        {
            var mbps = await DownloadProbe.MeasureAsync(CancellationToken.None);
            _out.WriteLine("download " + (mbps.HasValue ? mbps.Value.ToString("F1") + " Mbps" : "null"));
            Assert.NotNull(mbps);
            Assert.True(mbps > 0);
        }

        [Fact]
        public async Task Dns()
        {
            var (_, dns) = ReadNic();
            var m = await DnsProbe.MeasureAsync(dns, CancellationToken.None);
            _out.WriteLine($"current {m.Current.Answered}/{m.Current.Asked} median {m.Current.MedianMs?.ToString("F0")}");
            foreach (var c in m.Candidates) _out.WriteLine($"{c.Key} {c.Answered}/{c.Asked} median {c.MedianMs?.ToString("F0")}");
            Assert.InRange(m.Current.Answered, 0, m.Current.Asked);
            Assert.All(m.Candidates, c => Assert.Equal(10, c.Asked));
            Assert.Contains(m.Candidates, c => c.Answered >= 8);
        }

        [Fact]
        public async Task Sites()
        {
            var s = await SiteProbe.MeasureAsync(CancellationToken.None);
            _out.WriteLine("sites " + string.Join(" ", s.Select(x => x.ConnectMs.HasValue ? x.ConnectMs.Value.ToString("F0") : "null")));
            Assert.Equal(4, s.Count);
            Assert.True(s.Count(x => x.ConnectMs.HasValue) >= 3);
        }
    }
}
