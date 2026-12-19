using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Xunit;
using Xunit.Abstractions;

namespace InternetDoctor.Tests.Probes
{
    /// <summary>이 PC의 연결 목록을 읽기만 한다. 개수와 오류 번호만 출력한다.</summary>
    [Trait("Category", "Live")]
    public class LiveTcpStatsTests
    {
        readonly ITestOutputHelper _out;
        public LiveTcpStatsTests(ITestOutputHelper o) { _out = o; }

        static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [Fact]
        public async Task Tables_can_be_listed_and_denied_access_is_handled()
        {
            _out.WriteLine($"connections v4 {TcpStats.Ipv4Connections().Length} v6 {TcpStats.Ipv6Connections().Length} remote {new TcpStats().Connections().Count}");
            if (IsAdministrator()) return; // 거부되지 않고 실제로 켜지므로 여기까지만
            Assert.Empty(await AppUsageProbe.MeasureAsync());
        }

        /// <summary>이 시험이 만든 연결 하나로, 표에서 읽은 행을 윈도우가 같은 연결로 알아보는지 본다.</summary>
        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("::1")]
        public void Row_from_the_table_is_accepted_by_the_statistics_calls(string address)
        {
            var stats = new TcpStats();
            var listener = new TcpListener(IPAddress.Parse(address), 0);
            listener.Start();
            try
            {
                using (var client = new TcpClient(listener.LocalEndpoint.AddressFamily))
                {
                    client.Connect((IPEndPoint)listener.LocalEndpoint);
                    uint port = (ushort)IPAddress.HostToNetworkOrder((short)((IPEndPoint)client.Client.LocalEndPoint).Port);
                    var mine = TcpStats.Ipv4Connections().Concat(TcpStats.Ipv6Connections())
                        .Single(c => c.Pid == Process.GetCurrentProcess().Id && (c.V4?.LocalPort ?? c.V6!.Value.LocalPort) == port);
                    Assert.Equal(address.Contains(":"), mine.V6 != null);
                    Assert.False(stats.Read(mine)!.Collecting);
                    if (!IsAdministrator()) Assert.Equal(5, stats.SetCollecting(mine, true));
                }
            }
            finally { listener.Stop(); }
        }
    }
}
