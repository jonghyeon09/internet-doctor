using System.Collections.Generic;
using System.Linq;

namespace InternetDoctor.Model
{
    internal sealed record PingStats(int Sent, int Received, double? MedianMs)
    {
        public int Lost => Sent - Received;

        public static PingStats From(IReadOnlyList<double?> samples)
        {
            var ok = samples.Where(s => s.HasValue).Select(s => s!.Value).OrderBy(v => v).ToList();
            double? median = null;
            if (ok.Count > 0)
            {
                int mid = ok.Count / 2;
                median = ok.Count % 2 == 1 ? ok[mid] : (ok[mid - 1] + ok[mid]) / 2;
            }
            return new PingStats(samples.Count, ok.Count, median);
        }
    }

    /// <summary>PerProfile은 네트워크 프로필마다 따로 정한 DNS가 있는지다(읽지 못하면 있다고 본다). 사용자가 정한 것이고 우리가 되돌려 줄 수 없으므로 바꾸지 않는다.</summary>
    internal sealed record DnsConfig(IReadOnlyList<string> V4, IReadOnlyList<string> V6, bool V4Manual, bool V6Manual, bool Encrypted, bool PerProfile = false);
    internal sealed record AdapterInfo(string Id, string Description, bool IsWifi, double LinkMbps, bool SupportsGigabit, string? Gateway, DnsConfig Dns);
    internal sealed record ProxyInfo(bool Enabled, string Server, bool? Reachable, bool ByPolicy);
    /// <summary>Level: "disabled" "highlyrestricted" "restricted" "normal" "experimental" "unknown"</summary>
    internal sealed record AutoTuningInfo(string Level, bool ByPolicy);
    internal sealed record UpdateSharing(double? UploadMbps, int? Mode, bool ByPolicy);
    internal sealed record WifiInfo(int? SignalPercent, bool? Is24GHz, bool AccessDenied);

    /// <summary>UsageMbps가 null이면 읽지 못한 것이다. IsLaptop, IsManaged, IsMetered와 각 ByPolicy, DNS의 Manual·Encrypted는
    /// 읽지 못했을 때 true다(모르는 설정을 함부로 고치지 않는 쪽).</summary>
    internal sealed record PcState(
        AdapterInfo? Adapter, bool IsLaptop, bool IsManaged, bool IsMetered, bool VpnActive,
        ProxyInfo Proxy, AutoTuningInfo AutoTuning, UpdateSharing Sharing, double? UsageMbps, WifiInfo? Wifi);

    internal sealed record PathMeasure(PingStats Gateway, PingStats? IspHop, bool HopsAmbiguous, PingStats Anchor, bool Online);
    /// <summary>Key: "current" "cloudflare" "google" "kt"</summary>
    internal sealed record DnsServerResult(string Key, int Asked, int Answered, double? MedianMs);
    internal sealed record DnsMeasure(DnsServerResult Current, IReadOnlyList<DnsServerResult> Candidates);
    internal sealed record SiteMeasure(string Host, double? ConnectMs);

    /// <summary>NamesResolve는 윈도우를 통해 이름이 풀리는지, WebWorks는 시스템 설정(프록시, 스크립트)을 따르는 웹 접속이 되는지다.
    /// 답하지 않는 DNS 서버나 프록시를 찾았을 때만 재고, 재지 않았거나 알 수 없으면 null이다.</summary>
    internal sealed record Measurements(
        PcState Pc, PathMeasure Path, DnsMeasure Dns, double? DownloadMbps, IReadOnlyList<SiteMeasure> Sites,
        bool? NamesResolve = null, bool? WebWorks = null);
}
