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
