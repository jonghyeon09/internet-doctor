using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class CimReaderTests
    {
        [Theory]
        [InlineData(0, 254, "disabled", false)]
        [InlineData(1, 254, "highlyrestricted", false)]
        [InlineData(2, 254, "restricted", false)]
        [InlineData(3, 254, "normal", false)]
        [InlineData(4, 254, "normal", false)] // experimental: 제한이 아니다
        [InlineData(77, 254, "unknown", false)]
        [InlineData(3, 0, "disabled", true)]
        [InlineData(0, 3, "normal", true)]
        public void AutoTuning(int local, int policy, string level, bool byPolicy) =>
            Assert.Equal(new AutoTuningInfo(level, byPolicy), CimReader.ToAutoTuning(local, policy));

        [Theory]
        [InlineData("0,1,2,3,4", false)]
        [InlineData("0,1,2,3,4,6", true)]
        [InlineData("0,2500", true)]
        [InlineData("", false)]
        [InlineData("auto,x", false)]
        public void Gigabit(string values, bool expected) =>
            Assert.Equal(expected, CimReader.IncludesGigabit(values.Split(',')));
    }
}
