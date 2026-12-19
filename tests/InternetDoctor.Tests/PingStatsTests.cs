using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests
{
    public class PingStatsTests
    {
        [Fact]
        public void Median_ignores_lost()
        {
            var s = PingStats.From(new double?[] { 1, null, 3, 2 });
            Assert.Equal(4, s.Sent);
            Assert.Equal(3, s.Received);
            Assert.Equal(1, s.Lost);
            Assert.Equal(2, s.MedianMs);
        }

        [Fact]
        public void All_lost_has_no_median() =>
            Assert.Null(PingStats.From(new double?[] { null, null }).MedianMs);

        [Fact]
        public void Even_count_averages_middle() =>
            Assert.Equal(2.5, PingStats.From(new double?[] { 1, 2, 3, 4 }).MedianMs);
    }
}
