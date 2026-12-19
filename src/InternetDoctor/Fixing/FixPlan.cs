using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using InternetDoctor.Model;

namespace InternetDoctor.Fixing
{
    /// <summary>문제 하나를 고칠 때 지금 값(From)과 바꿀 값(To). 둘 다 되돌리기 파일과 권한 쪽에 그대로 넘길 수 있다.
    /// ProxyServer는 From을 읽을 때의 프록시 주소이고 다른 문제에서는 null이다.</summary>
    internal sealed record FixPlan(ProblemId Id, FixOp From, FixOp To, string? ProxyServer = null)
    {
        public static bool CanFix(Problem p) =>
            p.CanFix && (p.Id == ProblemId.Dns || p.Id == ProblemId.Proxy || p.Id == ProblemId.AutoTuning || p.Id == ProblemId.UpdateSharing);

        /// <summary>읽지 못하거나, 나중에 되돌릴 수 없거나, 검사한 뒤로 값이 바뀌었으면 null이고 그 문제는 고치지 않는다.</summary>
        public static FixPlan? TryCreate(Problem p, PcState scanned, ISettings s)
        {
            try
            {
                var (from, to) = Read(p, scanned, s);
                return new FixPlan(p.Id, Checked(from), Checked(to), p.Id == ProblemId.Proxy ? scanned.Proxy.Server : null);
            }
            catch (Exception) { return null; }
        }

        static (FixOp From, FixOp To) Read(Problem p, PcState scanned, ISettings s)
        {
            switch (p.Id)
            {
                case ProblemId.Dns:
                    var adapter = scanned.Adapter ?? throw new InvalidOperationException("no adapter");
                    var now = s.ReadDns(adapter.Id);
                    Require(IsSame(adapter.Dns, now) && !now.PerProfile); // 프로필마다 정한 것은 되돌려 줄 수 없다
                    var candidate = new SetDnsCandidate(adapter.Id, p.Detail ?? "");
                    return (RestoreDns.Capture(adapter.Id, now), RestoreDns.Expected(candidate, now, s.IsIpv6Enabled(adapter.Id)));
                case ProblemId.Proxy:
                    Require(s.ReadProxyServer() == scanned.Proxy.Server && UndoStore.IsStorableProxyServer(scanned.Proxy.Server));
                    return Simple(new SetProxyEnabled(false), new SetProxyEnabled(scanned.Proxy.Enabled), s);
                case ProblemId.AutoTuning:
                    return Simple(new SetAutoTuning("normal"), new SetAutoTuning(scanned.AutoTuning.Level), s);
                case ProblemId.UpdateSharing:
                    return Simple(new SetUpdateSharing(0), new SetUpdateSharing(scanned.Sharing.Mode ?? throw new InvalidOperationException("mode unknown")), s);
                default:
                    throw new NotSupportedException();
            }
        }

        static (FixOp, FixOp) Simple(FixOp to, FixOp scanned, ISettings s)
        {
            var now = to.Current(s);
            Require(now == scanned && now != to);
            return (now, to);
        }

        static void Require(bool asScanned)
        {
            if (!asScanned) throw new InvalidOperationException("changed since the scan");
        }

        static FixOp Checked(FixOp op) => FixOp.TryParse(op.Encode()) ?? throw new InvalidOperationException("operation cannot be stored");

        static bool IsSame(DnsConfig scanned, DnsConfig now) =>
            scanned.V4Manual == now.V4Manual && scanned.V6Manual == now.V6Manual && scanned.Encrypted == now.Encrypted
            && IsSame(scanned.V4, now.V4) && IsSame(scanned.V6, now.V6);

        /// <summary>검사는 쓰고 있는 주소를, 설정은 적힌 주소를 읽으므로 fe80 주소의 영역 번호는 한쪽에만 있을 수 있다.</summary>
        static bool IsSame(IReadOnlyList<string> scanned, IReadOnlyList<string> now) =>
            scanned.Select(WithoutZone).SequenceEqual(now.Select(WithoutZone));

        static IPAddress WithoutZone(string address) => new IPAddress(IPAddress.Parse(address).GetAddressBytes());
    }
}
