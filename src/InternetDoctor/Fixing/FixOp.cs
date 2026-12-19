using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using InternetDoctor.Model;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>설정 변경 하나. 관리자 권한 프로세스와 되돌리기 파일에는 Encode한 글자로 넘긴다.</summary>
    internal abstract record FixOp
    {
        const int MaxLength = 512;
        protected const int MaxServers = 4;
        protected const string Automatic = "dhcp";

        public virtual bool NeedsAdmin => true;

        public abstract string Encode();

        /// <summary>지금 설정이 이 작업을 마친 상태와 같은지. 읽지 못하면 예외.</summary>
        public abstract bool IsCurrent(ISettings s);

        /// <summary>이 작업이 바꿀 값을 지금 상태로 되돌리는 작업. 읽지 못하거나 나중에 되돌릴 수 없는 값이면 예외.</summary>
        public FixOp Current(ISettings s)
        {
            var now = ReadCurrent(s);
            return TryParse(now.Encode()) != null ? now : throw new InvalidOperationException("current value cannot be restored later");
        }

        protected abstract FixOp ReadCurrent(ISettings s);

        /// <summary>밖에서 온 글자를 믿지 않는 경계다. 정해진 모양이 아니면 null이고, 결과는 해석한 값으로만 만든다.</summary>
        public static FixOp? TryParse(string text)
        {
            if (text == null || text.Length > MaxLength) return null;
            var f = text.Split('|');
            switch (f[0])
            {
                case "dns" when f.Length == 3:
                    var candidate = DnsCandidates.All.FirstOrDefault(c => c.Key == f[2]);
                    return AdapterId(f[1]) is string id && candidate != null ? new SetDnsCandidate(id, candidate.Key) : null;
                case "dnsset" when f.Length == 4:
                    return AdapterId(f[1]) is string adapter
                        && TryServers(f[2], AddressFamily.InterNetwork, out var v4)
                        && TryServers(f[3], AddressFamily.InterNetworkV6, out var v6)
                        ? new RestoreDns(adapter, v4, v6) : null;
                case "autotuning" when f.Length == 2:
                    return SetAutoTuning.Levels.FirstOrDefault(l => l == f[1]) is string level ? new SetAutoTuning(level) : null;
                case "sharing" when f.Length == 2:
                    int mode = Array.IndexOf(SetUpdateSharing.Modes, f[1]);
                    return mode >= 0 ? new SetUpdateSharing(mode) : null;
                case "proxy" when f.Length == 2:
                    return f[1] == "1" ? new SetProxyEnabled(true) : f[1] == "0" ? new SetProxyEnabled(false) : null;
                default:
                    return null;
            }
        }

        /// <summary>윈도우가 어댑터 이름으로 쓰는 {대문자} 모양.</summary>
        static string? AdapterId(string text) => Guid.TryParseExact(text, "B", out var id) ? id.ToString("B").ToUpperInvariant() : null;

        /// <summary>자동이면 servers가 null이다.</summary>
        static bool TryServers(string text, AddressFamily family, out string[]? servers)
        {
            servers = null;
            if (text == Automatic) return true;
            servers = ParseServers(text.Split(','), family);
            return servers != null;
        }

        /// <summary>1~4개이고 모두 그 종류의 주소일 때만 표준 모양으로 다시 써서 준다. 아니면 null.</summary>
        protected static string[]? ParseServers(IReadOnlyList<string> servers, AddressFamily family)
        {
            if (servers.Count < 1 || servers.Count > MaxServers) return null;
            var parsed = servers.Select(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == family ? ip.ToString() : null).ToList();
            return parsed.Contains(null) ? null : parsed.Select(s => s!).ToArray();
        }
    }

    /// <summary>후보 DNS로 바꾼다. IPv6는 그 어댑터가 IPv6 DNS를 쓰고 있을 때만 바꾼다.</summary>
    internal sealed record SetDnsCandidate(string AdapterId, string Key) : FixOp
    {
        public override string Encode() => $"dns|{AdapterId}|{Key}";

        public override bool IsCurrent(ISettings s)
        {
            var now = s.ReadDns(AdapterId);
            return RestoreDns.Expected(this, now, s.IsIpv6Enabled(AdapterId)).IsStateOf(now);
        }

        protected override FixOp ReadCurrent(ISettings s) => RestoreDns.Capture(AdapterId, s.ReadDns(AdapterId));
    }

    /// <summary>DNS를 정확히 이 상태로 만든다. null은 자동(DHCP)이다.</summary>
    internal sealed record RestoreDns(string AdapterId, string[]? V4, string[]? V6) : FixOp
    {
        public override string Encode() => $"dnsset|{AdapterId}|{Text(V4)}|{Text(V6)}";

        static string Text(string[]? servers) => servers == null ? Automatic : string.Join(",", servers);

        /// <summary>지금 상태로 되돌리는 작업. 나중에 되돌릴 수 없는 상태면 예외이므로 그 항목은 바꾸지 않게 된다.</summary>
        public static RestoreDns Capture(string adapterId, DnsConfig current) => new RestoreDns(adapterId,
            current.V4Manual ? Restorable(current.V4, AddressFamily.InterNetwork) : null,
            current.V6Manual ? Restorable(current.V6, AddressFamily.InterNetworkV6) : null);

        static string[] Restorable(IReadOnlyList<string> servers, AddressFamily family) =>
            ParseServers(servers, family) ?? throw new InvalidOperationException("dns state cannot be restored later");

        /// <summary>before인 어댑터에 op를 적용한 뒤의 정확한 상태. IPv6가 꺼진 어댑터의 IPv6 DNS는 그대로 둔다.</summary>
        public static RestoreDns Expected(SetDnsCandidate op, DnsConfig before, bool ipv6Enabled)
        {
            var candidate = DnsCandidates.All.First(c => c.Key == op.Key);
            return ipv6Enabled && before.V6.Count > 0 && candidate.V6.Length > 0
                ? new RestoreDns(op.AdapterId, candidate.V4, candidate.V6)
                : new RestoreDns(op.AdapterId, candidate.V4, Capture(op.AdapterId, before).V6);
        }

        public override bool IsCurrent(ISettings s) => IsStateOf(s.ReadDns(AdapterId));
        protected override FixOp ReadCurrent(ISettings s) => Capture(AdapterId, s.ReadDns(AdapterId));

        public bool IsStateOf(DnsConfig current) => IsV4StateOf(current) && IsV6StateOf(current);
        public bool IsV4StateOf(DnsConfig current) => Same(V4, current.V4, current.V4Manual);
        public bool IsV6StateOf(DnsConfig current) => Same(V6, current.V6, current.V6Manual);

        /// <summary>자동이면 DHCP가 준 주소는 달라질 수 있으므로 비교하지 않는다. 직접 정한 주소는 순서와 영역 번호까지 같아야 한다.</summary>
        static bool Same(string[]? wanted, IReadOnlyList<string> current, bool manual) =>
            wanted == null ? !manual : manual && wanted.Select(IPAddress.Parse).SequenceEqual(current.Select(IPAddress.Parse));
    }

    internal sealed record SetAutoTuning(string Level) : FixOp
    {
        internal static readonly string[] Levels = { "disabled", "highlyrestricted", "restricted", "normal" };

        public override string Encode() => $"autotuning|{Level}";
        public override bool IsCurrent(ISettings s) => s.ReadAutoTuning() == Level;
        protected override FixOp ReadCurrent(ISettings s) => new SetAutoTuning(s.ReadAutoTuning());
    }

    /// <summary>0은 공유 안 함.</summary>
    internal sealed record SetUpdateSharing(int Mode) : FixOp
    {
        internal static readonly string[] Modes = { "0", "1", "2", "3" };

        public override string Encode() => FormattableString.Invariant($"sharing|{Mode}");
        public override bool IsCurrent(ISettings s) => s.ReadSharingMode() == Mode;
        protected override FixOp ReadCurrent(ISettings s) =>
            new SetUpdateSharing(s.ReadSharingMode() ?? throw new InvalidOperationException("sharing mode unreadable"));
    }

    /// <summary>현재 사용자의 설정이라 관리자 권한으로 실행하면 안 된다. 프록시 주소는 건드리지 않는다.</summary>
    internal sealed record SetProxyEnabled(bool Enabled) : FixOp
    {
        public override bool NeedsAdmin => false;
        public override string Encode() => Enabled ? "proxy|1" : "proxy|0";
        public override bool IsCurrent(ISettings s) => s.ReadProxyEnabled() == Enabled;
        protected override FixOp ReadCurrent(ISettings s) => new SetProxyEnabled(s.ReadProxyEnabled());
    }
}
