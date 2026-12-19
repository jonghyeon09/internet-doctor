using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Xunit;
using Xunit.Abstractions;

namespace InternetDoctor.Tests.Probes
{
    /// <summary>이 PC의 값을 읽기만 한다. 주소, 어댑터 이름·GUID, 와이파이 이름은 출력하지 않는다.</summary>
    [Trait("Category", "Live")]
    public class LivePcStateTests
    {
        readonly ITestOutputHelper _out;
        public LivePcStateTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public async Task ReadPc()
        {
            IProbes probes = new WindowsProbes();
            var pc = await probes.ReadPcAsync(CancellationToken.None);
            var a = pc.Adapter;
            _out.WriteLine($"adapter {a != null} wifi {a?.IsWifi} link {a?.LinkMbps} gigabit {a?.SupportsGigabit} gateway {a?.Gateway != null}");
            _out.WriteLine($"dns v4 {a?.Dns.V4.Count} v6 {a?.Dns.V6.Count} manual {a?.Dns.V4Manual}/{a?.Dns.V6Manual} encrypted {a?.Dns.Encrypted}");
            _out.WriteLine($"laptop {pc.IsLaptop} managed {pc.IsManaged} metered {pc.IsMetered} vpn {pc.VpnActive}");
            _out.WriteLine($"proxy {pc.Proxy.Enabled} reachable {pc.Proxy.Reachable} policy {pc.Proxy.ByPolicy}");
            _out.WriteLine($"autotuning {pc.AutoTuning.Level} policy {pc.AutoTuning.ByPolicy}");
            _out.WriteLine($"sharing mode {pc.Sharing.Mode} upload {pc.Sharing.UploadMbps?.ToString("F3") ?? "null"} policy {pc.Sharing.ByPolicy} usage {pc.UsageMbps:F3}");
            _out.WriteLine($"wifi info {pc.Wifi != null} signal {pc.Wifi?.SignalPercent} 2.4GHz {pc.Wifi?.Is24GHz} denied {pc.Wifi?.AccessDenied}");

            Assert.True(a != null, "no adapter"); // 실패해도 주소가 찍히지 않게 값 자체는 넘기지 않는다
            Assert.InRange(a!.LinkMbps, 1, 100_000);
            Assert.True(a.Gateway != null, "no gateway");
            Assert.InRange(a.Dns.V4.Count + a.Dns.V6.Count, 1, 20);
            Assert.Contains(pc.AutoTuning.Level, new[] { "disabled", "highlyrestricted", "restricted", "normal", "experimental" });
            Assert.NotNull(pc.Sharing.Mode);
            Assert.NotNull(pc.Sharing.UploadMbps);
            Assert.InRange(pc.Sharing.UploadMbps!.Value, 0, 100_000);
            Assert.InRange(pc.UsageMbps!.Value, 0, 100_000);
            Assert.Equal(a.IsWifi, pc.Wifi != null);
        }

        /// <summary>실패를 모름으로 바꾸는 경계를 거치지 않고 불러, 잘못 선언한 네이티브 호출이 가려지지 않게 한다.</summary>
        [Fact]
        public void Every_source_works_without_its_failure_boundary()
        {
            var s = new PcSources();
            var choice = s.Adapter();
            Assert.True(choice.Adapter != null, "no adapter");
            var best = AdapterProbe.ReadBestRoute();
            Assert.True(best != null, "no best route");
            var metrics = AdapterProbe.DefaultRouteMetrics();
            Assert.True(metrics.ContainsKey(choice.Index), "no default route metric for the adapter");
            Assert.True(s.AdapterBytes(choice.Index) > 0);
            _out.WriteLine($"best type {best!.Type} hardware {best.IsHardware} vpn {choice.VpnActive} default routes {metrics.Count}");
            var rows = AdapterProbe.ReadLinkRows();
            var active = rows.Where(r => r.Id == new System.Guid(choice.Adapter!.Id) && !r.IsFilter).ToList();
            Assert.True(active.Count == 1, "the active adapter is not in the interface table exactly once");
            Assert.True(active[0].IsUp && active[0].IsHardware == best.IsHardware && active[0].Type == best.Type, "interface table row differs");
            Assert.Equal(choice.Adapter!.LinkMbps, AdapterProbe.LinkMbps(active[0].ReceiveBitsPerSecond));
            _out.WriteLine($"interface rows {rows.Length} hardware up {rows.Count(r => r.IsHardware && r.IsUp)} of them filters {rows.Count(r => r.IsHardware && r.IsUp && r.IsFilter)} single real link {AdapterProbe.RealLink(rows) != null}");
            _out.WriteLine($"gigabit {s.SupportsGigabit(choice.Adapter!.Id)} files {s.PeerUploads().Count} mode {s.SharingMode()} level {s.AutoTuning().Level}");
            _out.WriteLine($"ras connections {RasReader.Connections().Length} real link known {choice.LinkId != null}");
            _out.WriteLine($"domain {ManagedPcProbe.IsDomainJoined()} aad {ManagedPcProbe.IsDeviceJoined()} mdm {ManagedPcProbe.IsMdmRegistered()}");
            _out.WriteLine($"metered {s.IsMetered()} battery {s.IsLaptop()} proxy {s.Proxy().Enabled} policies {s.ProxyByPolicy()}/{s.SharingByPolicy()}");

            var wireless = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211).ToList();
            foreach (var n in wireless)
            {
                var w = WifiProbe.Read(n.Id);
                _out.WriteLine($"wireless {n.OperationalStatus} signal {w.SignalPercent} 2.4GHz {w.Is24GHz} denied {w.AccessDenied}");
            }
            _out.WriteLine($"wireless adapters {wireless.Count}");
        }
    }
}
