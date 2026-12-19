using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class WebCheckTests
    {
        /// <summary>이 PC 안에서 한 번만 답하는 서버. 받은 요청과 함께 돌려준다.</summary>
        static async Task<(bool Answers, string Request)> AskAsync(string response, Func<int, bool> ask)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var serve = Task.Run(async () =>
                {
                    using (var client = await listener.AcceptTcpClientAsync())
                    using (var stream = client.GetStream())
                    {
                        var buffer = new byte[4096];
                        int count = await stream.ReadAsync(buffer, 0, buffer.Length);
                        var bytes = Encoding.ASCII.GetBytes(response);
                        await stream.WriteAsync(bytes, 0, bytes.Length);
                        return Encoding.ASCII.GetString(buffer, 0, count);
                    }
                });
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                bool answers = await Task.Run(() => ask(port));
                Assert.Same(serve, await Task.WhenAny(serve, Task.Delay(5000))); // 아무도 묻지 않았으면 멈춰 있다
                return (answers, await serve);
            }
            finally { listener.Stop(); }
        }

        static string Response(string status) => $"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

        [Theory]
        [InlineData("200 OK", true)]
        [InlineData("302 Found\r\nLocation: http://127.0.0.1:1/", false)] // 따라가지 않는다
        [InlineData("407 Proxy Authentication Required", false)]
        [InlineData("502 Bad Gateway", false)]
        public async Task Only_a_successful_answer_counts(string status, bool expected) =>
            Assert.Equal(expected, (await AskAsync(Response(status), port => WebCheck.Answers(new Uri($"http://127.0.0.1:{port}/"), null))).Answers);

        [Fact]
        public async Task Request_goes_through_the_given_proxy()
        {
            int used = 0;
            bool Ask(int port) => WebCheck.Answers(new Uri("https://site.invalid/"), new WebProxy("127.0.0.1", used = port));
            var (answers, request) = await AskAsync(Response("502 Bad Gateway"), Ask);
            Assert.False(answers);
            Assert.StartsWith("CONNECT site.invalid:443", request);
            Assert.False(await Task.Run(() => Ask(used))); // 이제 듣지 않는 프록시
        }

        [Fact]
        public async Task Cancelled_check_throws() =>
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WebCheck.WorksAsync(new CancellationToken(true)));

        [Fact]
        [Trait("Category", "Live")]
        public async Task Web_works_on_this_pc() => Assert.True(await WebCheck.WorksAsync(CancellationToken.None));
    }
}
