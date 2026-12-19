#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Ui.Demo
{
    /// <summary>
    /// 메모리에만 있는 가짜 PC 한 대. 측정, 설정, 권한 쪽을 모두 대신하고 되돌리기 파일은 임시 폴더에 둔다.
    /// 판정, 고치기, 되돌리기는 진짜 코드가 하므로 화면에는 실제와 같은 흐름이 보인다. 주소는 문서용(192.0.2.0/24)이다.
    /// </summary>
    internal sealed class DemoPc : IProbes, ISettings, IElevated, IDisposable
    {
        const string AdapterId = "{00000000-0000-0000-0000-0000000000D0}", DeadProxy = "192.0.2.9:8080";
        static readonly string[] FastServers = { "1.1.1.1", "1.0.0.1" };
        static readonly DnsConfig Automatic = new DnsConfig(new[] { "192.0.2.1" }, new string[0], false, false, false);

        readonly string _folder = Path.Combine(Path.GetTempPath(), "InternetDoctor-demo-" + Guid.NewGuid().ToString("N"));
        Measurements _scan = Healthy();
        DnsConfig _dns = Automatic;
        string _tuning = "normal";
        int? _sharing = 1;
        bool _proxy;

        public int StepMs = 700;
        public bool Declines, FailsProxy;
        /// <summary>권한 창이 떠 있는 것처럼, 그만두기를 눌러도 바로 끝나지 않는다.</summary>
        public bool IgnoresCancel;
        public IReadOnlyList<AppUsage> Apps = new[] { new AppUsage("GameLauncher", 31.4), new AppUsage("CloudBackup", 4.2) };
        /// <summary>이 이름의 단계("Dns", "Elevated" 등)에서 취소될 때까지 멈춘다.</summary>
        public string? HoldAt;
        /// <summary>두 번째 주소 서버가 대신 답한다.</summary>
        public bool HasSpareServer;
        /// <summary>프록시가 일부 접속에만 쓰여 웹은 열린다.</summary>
        public bool WebAvoidsProxy;
        bool _isServerDead;
        public bool HasWifi;

        /// <summary>네트워크 프로필에 정해 둔 서버라 바꿀 수 없다.</summary>
        public void SetDnsPerProfile() => _dns = Automatic with { V4Manual = true, PerProfile = true };

        bool IsFast => _dns.V4.SequenceEqual(FastServers);
        bool NamesResolve => !_isServerDead || IsFast || HasSpareServer;
        bool WebWorks => (!_proxy || WebAvoidsProxy) && NamesResolve;

        /// <summary>모르는 이름이면 null.</summary>
        public static DemoPc? Find(string name)
        {
            var pc = new DemoPc();
            return pc.Become(name) ? pc : null;
        }

        bool Become(string name)
        {
            var m = _scan;
            switch (name)
            {
                case "healthy": break;
                case "wifi":
                    UseWifi(new WifiInfo(32, true, false));
                    _scan = _scan with { Path = m.Path with { Gateway = new PingStats(50, 48, 46), IspHop = new PingStats(50, 47, 52), Anchor = new PingStats(50, 47, 58) } };
                    SlowDns();
                    _sharing = 3;
                    break;
                case "dns":
                    SlowDns();
                    _sharing = 3;
                    break;
                case "laptop":
                    UseWifi(new WifiInfo(82, false, false));
                    _scan = _scan with { Pc = _scan.Pc with { IsLaptop = true } };
                    SlowDns();
                    break;
                case "offline":
                    _scan = new Measurements(m.Pc, new PathMeasure(new PingStats(50, 50, 1.1), null, false, new PingStats(50, 0, null), false),
                        new DnsMeasure(new DnsServerResult("current", 10, 0, null), new DnsServerResult[0]), null, new SiteMeasure[0]);
                    break;
                case "proxy": _proxy = true; break;
                case "proxy-spare": _proxy = WebAvoidsProxy = true; break;
                case "dead-dns":
                case "dead-dns-spare":
                    _isServerDead = true;
                    HasSpareServer = name == "dead-dns-spare";
                    _scan = m with { Dns = m.Dns with { Current = new DnsServerResult("current", 10, 0, null) } };
                    break;
                case "unknown": _scan = m with { Path = m.Path with { Gateway = new PingStats(50, 0, null), IspHop = null } }; break;
                case "vpn": _scan = m with { DownloadMbps = 6.4, Pc = m.Pc with { VpnActive = true } }; break;
                case "app": _scan = m with { Pc = m.Pc with { UsageMbps = 38.2 } }; break;
                case "isp": _scan = m with { Path = m.Path with { IspHop = new PingStats(50, 50, 74), Anchor = new PingStats(50, 50, 88) } }; break;
                case "afterfix": // 하나는 좋아지고, 하나는 그대로, 하나는 잴 수 없고, 하나는 실패한다
                    SlowDns();
                    _sharing = 3;
                    _tuning = "disabled";
                    _proxy = FailsProxy = true;
                    break;
                case "undo": // 하나는 되돌릴 수 있고, 하나는 그사이 다른 곳에서 바뀌었다
                    Store.Save(new[]
                    {
                        new UndoEntry(ProblemId.Dns, new RestoreDns(AdapterId, null, null).Encode(), new RestoreDns(AdapterId, FastServers, null).Encode(), DateTime.Now.AddDays(-1), true),
                        new UndoEntry(ProblemId.UpdateSharing, "sharing|3", "sharing|0", DateTime.Now.AddDays(-1), true),
                    });
                    _dns = new DnsConfig(FastServers, new string[0], true, false, false);
                    _sharing = 2;
                    break;
                case "unplugged": // 설정을 바꾼 어댑터가 빠져 있다
                    const string gone = "{00000000-0000-0000-0000-0000000000BB}";
                    Store.Save(new[] { new UndoEntry(ProblemId.Dns, new RestoreDns(gone, null, null).Encode(), new RestoreDns(gone, FastServers, null).Encode(), DateTime.Now.AddDays(-1), true) });
                    break;
                case "damaged":
                    Directory.CreateDirectory(_folder);
                    File.WriteAllText(Path.Combine(_folder, "undo.json"), "[{\"Id\":");
                    break;
                case "metered": _scan = m with { Pc = m.Pc with { IsMetered = true } }; break;
                case "denied": UseWifi(new WifiInfo(null, null, true)); break;
                default: return false;
            }
            return true;
        }

        void SlowDns() => _scan = _scan with { Dns = _scan.Dns with { Current = new DnsServerResult("current", 10, 10, 84) } };
        void UseWifi(WifiInfo wifi)
        {
            _scan = _scan with { Pc = _scan.Pc with { Wifi = wifi, Adapter = _scan.Pc.Adapter! with { IsWifi = true, LinkMbps = 400 } } };
            HasWifi = true;
        }

        static Measurements Healthy() => new Measurements(
            new PcState(new AdapterInfo(AdapterId, "demo", false, 1000, true, "192.0.2.1", Automatic), false, false, false, false,
                new ProxyInfo(false, "", null, false), new AutoTuningInfo("normal", false), new UpdateSharing(0, 1, false), 0.2, null),
            new PathMeasure(new PingStats(50, 50, 1.1), new PingStats(50, 50, 5.6), false, new PingStats(50, 50, 9.2), true),
            new DnsMeasure(new DnsServerResult("current", 10, 10, 11), new[]
            {
                new DnsServerResult("cloudflare", 10, 10, 12), new DnsServerResult("google", 10, 10, 34), new DnsServerResult("kt", 10, 10, 13),
            }),
            94, new[] { new SiteMeasure("www.naver.com", 14), new SiteMeasure("www.daum.net", 15), new SiteMeasure("www.google.com", 38), new SiteMeasure("www.microsoft.com", 21) });

        UndoStore Store => new UndoStore(_folder);

        public Doctor CreateDoctor() => new Doctor(this, this, this, Store, _ => Task.FromResult(WebWorks), new LastReportFile(_folder, ReportText.Build), () => HasWifi);
        public static MainViewModel CreateModel(IDoctor doctor) => new MainViewModel(doctor, (r, changed) => ReportText.Build(r, changed), _ => { }, _ => { });

        public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

        Task Step(string name, CancellationToken ct) => Task.Delay(HoldAt == name ? Timeout.Infinite : StepMs, ct);

        // 측정: 지금의 가짜 설정을 반영한다
        PcState Pc => _scan.Pc with
        {
            Adapter = _scan.Pc.Adapter! with { Dns = _dns },
            Proxy = new ProxyInfo(_proxy, ReadProxyServer(), _proxy ? false : (bool?)null, false),
            AutoTuning = new AutoTuningInfo(_tuning, false),
            Sharing = new UpdateSharing(_sharing == 3 ? 4.6 : 0, _sharing, false),
        };

        public async Task<PcState> ReadPcAsync(CancellationToken ct) { await Step("Pc", ct); return Pc; }
        public async Task<PathMeasure> MeasurePathAsync(PcState pc, CancellationToken ct) { await Step("Path", ct); return _scan.Path; }
        public async Task<DnsMeasure> MeasureDnsAsync(PcState pc, CancellationToken ct)
        {
            await Step("Dns", ct);
            return IsFast ? _scan.Dns with { Current = new DnsServerResult("current", 10, 10, 12) } : _scan.Dns;
        }
        public async Task<IReadOnlyList<SiteMeasure>> MeasureSitesAsync(CancellationToken ct) { await Step("Sites", ct); return _scan.Sites.Select(s => NamesResolve ? s : s with { ConnectMs = null }).ToList(); }
        public async Task<double?> MeasureDownloadAsync(CancellationToken ct) { await Step("Download", ct); return _scan.DownloadMbps; }
        public Task<bool?> NamesResolveAsync(CancellationToken ct) => Task.FromResult<bool?>(NamesResolve);
        public Task<bool?> WebWorksAsync(CancellationToken ct) => Task.FromResult<bool?>(WebWorks);

        // 설정
        public bool AdapterExists(string id) => string.Equals(id, AdapterId, StringComparison.OrdinalIgnoreCase);
        public DnsConfig ReadDns(string id) => _dns;
        public bool IsIpv6Enabled(string id) => false;
        public string ReadAutoTuning() => _tuning;
        public int? ReadSharingMode() => _sharing;
        public bool ReadProxyEnabled() => _proxy;
        public string ReadProxyServer() => _proxy ? DeadProxy : "";
        public Task<bool> IsOnlineAsync() => Task.FromResult(_scan.Path.Online && NamesResolve);

        public void Apply(FixOp op)
        {
            switch (op)
            {
                case RestoreDns d: _dns = d.V4 == null ? Automatic : new DnsConfig(d.V4, new string[0], true, false, false); break;
                case SetAutoTuning a: _tuning = a.Level; break;
                case SetUpdateSharing u: _sharing = u.Mode; break;
                case SetProxyEnabled _ when FailsProxy: throw new SettingChangeException(true, new InvalidOperationException("demo"));
                case SetProxyEnabled p: _proxy = p.Enabled; break;
            }
        }

        // 권한 쪽: 권한 창 없이 같은 코드로 가짜 설정을 바꾼다
        public async Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct)
        {
            if (IgnoresCancel) await Task.Delay(Timeout.Infinite);
            await Step("Elevated", ct);
            if (Declines) return new ElevatedReply(true, true, new OpResult[0], null, "declined");
            if (ops[0] == ElevatedHost.AppUsageOp) return new ElevatedReply(false, true, new OpResult[0], Apps, null);
            return new ElevatedReply(false, true, await ElevatedHost.ExecuteAsync(ops, wasOnline, this), null, null);
        }
    }
}
#endif
