using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>메모리에만 있는 설정. 이 PC는 건드리지 않는다.</summary>
    internal sealed class FakeSettings : ISettings
    {
        public const string Adapter = "{00000000-0000-0000-0000-0000000000AA}", OtherAdapter = "{00000000-0000-0000-0000-0000000000BB}";
        public static readonly DnsConfig Automatic = new DnsConfig(new[] { "192.0.2.1" }, new string[0], false, false, false);

        public readonly Dictionary<string, DnsConfig> Dns =
            new Dictionary<string, DnsConfig>(StringComparer.OrdinalIgnoreCase) { [Adapter] = Automatic };
        public string AutoTuning = "normal";
        public int? SharingMode = 1;
        public bool ProxyEnabled;
        public string ProxyServer = "";
        public bool Ipv6Enabled = true;
        public bool Unreadable;
        public Action<FixOp>? BeforeApply;
        public Func<bool> Online = () => true;
        public int OnlineChecks;
        public readonly List<FixOp> Applied = new List<FixOp>();

        T Read<T>(Func<T> value) => Unreadable ? throw new InvalidOperationException("unreadable") : value();

        public bool AdapterExists(string id) => Dns.ContainsKey(id);
        public DnsConfig ReadDns(string id) => Read(() => Dns[id]);
        public bool IsIpv6Enabled(string id) => Read(() => Ipv6Enabled);
        public string ReadAutoTuning() => Read(() => AutoTuning);
        public int? ReadSharingMode() => Read(() => SharingMode);
        public bool ReadProxyEnabled() => Read(() => ProxyEnabled);
        public string ReadProxyServer() => Read(() => ProxyServer);
        public Task<bool> IsOnlineAsync() { OnlineChecks++; return Task.FromResult(Online()); }

        public void Apply(FixOp op)
        {
            Applied.Add(op);
            BeforeApply?.Invoke(op); // 여기서 던지면 아래는 바뀌지 않는다
            switch (op)
            {
                case SetDnsCandidate c: Store(RestoreDns.Expected(c, Dns[c.AdapterId], Ipv6Enabled)); break;
                case RestoreDns d: Store(d); break;
                case SetAutoTuning a: AutoTuning = a.Level; break;
                case SetUpdateSharing u: SharingMode = u.Mode; break;
                case SetProxyEnabled p: ProxyEnabled = p.Enabled; break;
            }
        }

        void Store(RestoreDns d) =>
            Dns[d.AdapterId] = new DnsConfig(d.V4 ?? Automatic.V4, d.V6 ?? Automatic.V6, d.V4 != null, d.V6 != null, false);
    }
}
