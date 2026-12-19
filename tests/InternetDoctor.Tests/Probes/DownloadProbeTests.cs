using System;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class DownloadProbeTests
    {
        static readonly TimeSpan S1 = TimeSpan.FromSeconds(1);

        [Fact] public void Octet_stream_gives_mbps() => Assert.Equal(100.0, DownloadProbe.Interpret(200, "application/octet-stream", 12_500_000, S1));
        [Fact] public void Login_page_is_unknown() => Assert.Null(DownloadProbe.Interpret(200, "text/html", 5_000, S1));
        [Fact] public void Null_content_type_is_unknown() => Assert.Null(DownloadProbe.Interpret(200, null, 5_000, S1));
        [Theory] [InlineData(302)] [InlineData(403)] [InlineData(429)]
        public void Non_200_is_unknown(int status) => Assert.Null(DownloadProbe.Interpret(status, "application/octet-stream", 12_500_000, S1));
        [Fact] public void Zero_bytes_is_unknown() => Assert.Null(DownloadProbe.Interpret(200, "application/octet-stream", 0, TimeSpan.FromSeconds(4)));
        [Fact] public void Zero_elapsed_is_unknown() => Assert.Null(DownloadProbe.Interpret(200, "application/octet-stream", 100, TimeSpan.Zero));
        [Fact] public void Content_type_is_case_insensitive() => Assert.Equal(100.0, DownloadProbe.Interpret(200, "Application/Octet-Stream", 12_500_000, S1));
    }
}
