using System.Collections.Generic;
using InternetDoctor.Model;

namespace InternetDoctor.Tests
{
    /// <summary>정상인 PC의 기준 측정값. 테스트는 with로 한 값만 바꾼다.</summary>
    internal static class Fakes
    {
        static PingStats Ping(double ms) =>
            new PingStats(Thresholds.PingCount, Thresholds.PingCount, ms);

        static DnsConfig Dns() =>
            new DnsConfig(new[] { "192.168.0.1" }, new string[0], false, false, false);

        static PcState Pc(bool wifi) => new PcState(
            Adapter: new AdapterInfo(
                Id: wifi ? "wifi0" : "eth0",
                Description: wifi ? "Wi-Fi adapter" : "Ethernet adapter",
                IsWifi: wifi,
                LinkMbps: wifi ? 400 : 1000,
                SupportsGigabit: true,
                Gateway: "192.168.0.1",
                Dns: Dns()),
            IsLaptop: false, IsManaged: false, IsMetered: false, VpnActive: false,
            Proxy: new ProxyInfo(false, "", null, false),
            AutoTuning: new AutoTuningInfo("normal", false),
            Sharing: new UpdateSharing(0, 1, false),
            UsageMbps: 0.1,
            Wifi: wifi ? new WifiInfo(90, false, false) : null);

        static Measurements Build(bool wifi) => new Measurements(
            Pc(wifi),
            new PathMeasure(Ping(wifi ? 4 : 1), Ping(6), false, Ping(15), true),
            new DnsMeasure(
                new DnsServerResult("current", 10, 10, 10),
                new List<DnsServerResult>
                {
                    new DnsServerResult("cloudflare", 10, 10, 12),
                    new DnsServerResult("google", 10, 10, 12),
                    new DnsServerResult("kt", 10, 10, 12),
                }),
            200,
            new List<SiteMeasure>
            {
                new SiteMeasure("site1.example", 20), new SiteMeasure("site2.example", 20),
                new SiteMeasure("site3.example", 20), new SiteMeasure("site4.example", 20),
            });

        public static Measurements HealthyWired() => Build(false);
        public static Measurements HealthyWifi() => Build(true);
    }
}
