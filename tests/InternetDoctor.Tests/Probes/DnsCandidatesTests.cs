using System.Linq;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class DnsCandidatesTests
    {
        [Fact]
        public void Values_match_spec()
        {
            Assert.Equal(new[] { "cloudflare", "google", "kt" }, DnsCandidates.All.Select(c => c.Key).ToArray());
            var cf = DnsCandidates.All[0];
            Assert.Equal(new[] { "1.1.1.1", "1.0.0.1" }, cf.V4);
            Assert.Equal(new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" }, cf.V6);
            var g = DnsCandidates.All[1];
            Assert.Equal(new[] { "8.8.8.8", "8.8.4.4" }, g.V4);
            Assert.Equal(new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }, g.V6);
            var kt = DnsCandidates.All[2];
            Assert.Equal(new[] { "168.126.63.1", "168.126.63.2" }, kt.V4);
            Assert.Empty(kt.V6);
        }
    }
}
