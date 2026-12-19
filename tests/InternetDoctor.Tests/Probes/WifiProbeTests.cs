using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class WifiProbeTests
    {
        [Theory]
        [InlineData(2_412_000u, true)]
        [InlineData(2_437_000u, true)]
        [InlineData(2_484_000u, true)]
        [InlineData(5_180_000u, false)]
        [InlineData(5_975_000u, false)]
        public void Is24GHz(uint khz, bool expected) => Assert.Equal(expected, WifiProbe.Is24GHz(khz));

        [Fact]
        public void Native_layouts_match_the_documented_x64_sizes()
        {
            Assert.Equal((604, 360, 92), WifiProbe.LayoutSizes);
        }

        [Theory]
        [InlineData(5, true)]
        [InlineData(1168, false)]
        public void Error_codes(int error, bool denied) =>
            Assert.Equal(new WifiInfo(null, null, denied), WifiProbe.Failed(error));
    }
}
