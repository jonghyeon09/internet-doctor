using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>브라우저처럼 시스템 프록시 설정을 따르는 웹 접속이 되는지. 사이트 측정과 OnlineCheck는 프록시를 거치지 않는다.</summary>
    internal static class WebCheck
    {
        const int AnswerLimitMs = 5000;
        static readonly TimeSpan Limit = TimeSpan.FromSeconds(8); // 프록시 자동 검색까지 포함

        /// <summary>이미 재는 사이트 중 하나라도 답하면 true. 취소되면 OperationCanceledException.</summary>
        public static async Task<bool> WorksAsync(CancellationToken ct)
        {
            // 부를 때마다 새로 읽어야 방금 바꾼 설정을 따른다
            var sites = await Task.WhenAll(SiteProbe.Hosts.Select(host =>
                SafeRead.RunAsync(() => Answers(new Uri("https://" + host + "/"), WebRequest.GetSystemWebProxy()), false, ct, Limit))).ConfigureAwait(false);
            return sites.Any(ok => ok);
        }

        /// <summary>프록시의 오류 화면이나 로그인 화면으로 보내는 답은 되는 것이 아니다. 다른 주소로 옮겨 가지 않고 본문도 읽지 않는다.</summary>
        internal static bool Answers(Uri address, IWebProxy? proxy)
        {
            try
            {
                var request = WebRequest.CreateHttp(address);
                request.Proxy = proxy;
                request.AllowAutoRedirect = false;
                request.KeepAlive = false;
                request.Timeout = AnswerLimitMs;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    bool ok = response.StatusCode == HttpStatusCode.OK;
                    request.Abort(); // 닫을 때 남은 본문을 받지 않는다
                    return ok;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
