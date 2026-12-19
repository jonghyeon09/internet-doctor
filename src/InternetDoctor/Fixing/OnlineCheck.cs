using System;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>바꾼 뒤에도 인터넷이 되는지. 사이트 측정과 달리 지금 설정된 DNS가 실제로 답해야 된다고 본다.</summary>
    internal static class OnlineCheck
    {
        const int ConnectLimitMs = 2000;
        static readonly TimeSpan NamesLimit = TimeSpan.FromSeconds(10);
        const ushort TypeA = 1;
        const uint BypassCache = 8;
        const int FreeRecordList = 1;

        /// <summary>사이트 하나라도 이름이 풀리고 연결되면 true.</summary>
        public static async Task<bool> IsOnlineAsync()
        {
            var sites = await Task.WhenAll(SiteProbe.Hosts.Select(IsReachableAsync)).ConfigureAwait(false);
            return sites.Any(ok => ok);
        }

        static async Task<bool> IsReachableAsync(string host)
        {
            var none = new IPAddress[0];
            var found = await SafeRead.RunAsync(() => AnswersNow(host) ? Dns.GetHostAddresses(host) : none, none, CancellationToken.None).ConfigureAwait(false);
            var times = await Task.WhenAll(found.Select(a => TcpConnect.TimeAsync(a, 443, ConnectLimitMs, CancellationToken.None))).ConfigureAwait(false);
            return times.Any(t => t.HasValue);
        }

        /// <summary>저장된 답 없이 이름 하나라도 풀리면 true. 예비 DNS 서버까지 물어볼 시간을 주고, 그때까지 답이 없으면 안 풀리는 것이다.
        /// 묻는 일 자체를 하지 못했으면 null. 취소되면 OperationCanceledException.</summary>
        /// <param name="answers">시험용: 기본은 AnswersNow.</param>
        internal static async Task<bool?> NamesResolveAsync(CancellationToken ct, Func<string, bool>? answers = null, TimeSpan? limit = null)
        {
            var ask = answers ?? AnswersNow;
            var found = await Task.WhenAll(SiteProbe.Hosts.Select(host =>
                SafeRead.RunAsync(() => SafeRead.Value<bool?>(() => ask(host), null), false, ct, limit ?? NamesLimit))).ConfigureAwait(false);
            return found.Contains(true) ? true : found.Contains(null) ? null : (bool?)false;
        }

        /// <summary>검사 때 저장된 답이 죽은 DNS를 가리지 않게 저장된 답을 쓰지 않고 묻는다.</summary>
        internal static bool AnswersNow(string host)
        {
            int status = DnsQuery(host, TypeA, BypassCache, IntPtr.Zero, out IntPtr records, IntPtr.Zero);
            if (records != IntPtr.Zero) DnsRecordListFree(records, FreeRecordList);
            return status == 0;
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode)]
        static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr records, IntPtr reserved);
        [DllImport("dnsapi.dll")] static extern void DnsRecordListFree(IntPtr records, int freeType);
    }
}
