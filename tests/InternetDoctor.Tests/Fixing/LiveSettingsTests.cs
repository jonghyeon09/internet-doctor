using System.Linq;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Probes;
using Xunit;
using Xunit.Abstractions;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>이 PC의 값을 읽기만 한다. Apply는 부르지 않고 주소와 GUID는 출력하지 않는다.</summary>
    [Trait("Category", "Live")]
    public class LiveSettingsTests
    {
        readonly ITestOutputHelper _out;
        public LiveSettingsTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void Every_value_can_be_read_and_kept_as_an_undo_value()
        {
            ISettings s = new WindowsSettings();
            var choice = AdapterProbe.Read();
            Assert.True(choice.Adapter != null, "no adapter"); // 실패해도 주소가 찍히지 않게 값 자체는 넘기지 않는다
            string id = choice.Adapter!.Id;
            Assert.True(s.AdapterExists(id), "adapter not found");
            Assert.True(s.AdapterExists(id.ToLowerInvariant()), "adapter not found by lower-case id");
            Assert.False(s.AdapterExists(FakeSettings.Adapter));
            Assert.True(WindowsSettings.InterfaceIndex(id) == choice.Index, "interface index differs");

            var dns = s.ReadDns(id);
            var probe = choice.Adapter.Dns;
            Assert.Equal((probe.V4Manual, probe.V6Manual, probe.Encrypted, probe.PerProfile), (dns.V4Manual, dns.V6Manual, dns.Encrypted, dns.PerProfile));
            Assert.True(dns.V4.SequenceEqual(probe.V4) && dns.V6.SequenceEqual(probe.V6), "dns servers differ from the probe");

            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().First(n => n.Id == id);
            bool hasV6Properties = Record.Exception(() => nic.GetIPProperties().GetIPv6Properties()) == null;
            Assert.Equal(hasV6Properties, s.IsIpv6Enabled(id));

            var now = RestoreDns.Capture(id, dns);
            Assert.True(FixOp.TryParse(now.Encode()) is RestoreDns, "captured dns does not parse");
            Assert.True(now.IsCurrent(s), "captured dns is not the current state");
            foreach (var op in new FixOp[] { new SetDnsCandidate(id, "google"), new SetAutoTuning("normal"), new SetUpdateSharing(0), new SetProxyEnabled(false) })
                Assert.True(op.Current(s).IsCurrent(s), op.GetType().Name + " has no usable undo value");
            _out.WriteLine($"dns v4 {dns.V4.Count} v6 {dns.V6.Count} manual {dns.V4Manual}/{dns.V6Manual} tuning {s.ReadAutoTuning()} sharing {s.ReadSharingMode()} proxy {s.ReadProxyEnabled()} ipv6 {s.IsIpv6Enabled(id)}");
        }

        /// <summary>메서드 정의만 읽고 실행하지 않는다.</summary>
        [Fact]
        public void Sharing_method_takes_the_mode_as_a_byte()
        {
            using (var config = WindowsSettings.SharingConfig())
            using (var arguments = WindowsSettings.SharingArguments(config, 3))
                Assert.Equal((byte)3, arguments["downloadMode"]);
        }

        /// <summary>표를 읽지 못하면 예외가 난다. 어느 쪽인지는 PC마다 다르다.</summary>
        [Fact]
        public void Wifi_devices_can_be_listed() => _out.WriteLine("has wifi " + AdapterProbe.HasWifi());

        [Fact]
        public async Task This_pc_is_online() => Assert.True(await new WindowsSettings().IsOnlineAsync());

        [Fact]
        public void Fresh_lookup_tells_a_missing_name()
        {
            Assert.True(OnlineCheck.AnswersNow("www.microsoft.com"));
            Assert.False(OnlineCheck.AnswersNow("no-such-name.invalid"));
        }
    }
}
