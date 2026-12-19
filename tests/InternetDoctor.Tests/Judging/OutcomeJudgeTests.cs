using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;

namespace InternetDoctor.Tests.Judging
{
    public class OutcomeJudgeTests
    {
        static DnsServerResult Dns(double? ms, int answered = 10, int asked = 10) => new DnsServerResult("current", asked, answered, ms);
        static readonly DnsServerResult Silent = Dns(null, 0);

        [Theory]
        [InlineData(100, 69, "Improved")]
        [InlineData(100, 70, "Improved")]
        [InlineData(100, 71, "NoChange")]
        [InlineData(60, 41, "NoChange")] // 30%는 넘지만 19ms
        [InlineData(60, 40, "Improved")]
        [InlineData(100, 140, "NoChange")]
        public void Dns_needs_30_percent_and_20_ms(double before, double after, string expected) =>
            Assert.Equal(expected, OutcomeJudge.Dns(Dns(before), Dns(after)).ToString());

        [Fact]
        public void Dns_that_starts_answering_is_improved()
        {
            Assert.Equal(Outcome.Improved, OutcomeJudge.Dns(Silent, Dns(20)));
            Assert.Equal(Outcome.Improved, OutcomeJudge.Dns(Dns(10, 5), Dns(30))); // 절반만 답하던 서버
        }

        [Fact]
        public void Dns_that_does_not_answer_afterwards_is_no_change()
        {
            Assert.Equal(Outcome.NoChange, OutcomeJudge.Dns(Silent, Silent));
            Assert.Equal(Outcome.NoChange, OutcomeJudge.Dns(Dns(100), Silent));
            Assert.Equal(Outcome.NoChange, OutcomeJudge.Dns(Dns(100), Dns(10, 2))); // 답한 두 번만 빨랐다
        }

        [Fact]
        public void Dns_that_was_not_asked_is_unmeasured()
        {
            Assert.Equal(Outcome.ChangedUnmeasured, OutcomeJudge.Dns(Dns(100), Dns(null, 0, 0)));
            Assert.Equal(Outcome.ChangedUnmeasured, OutcomeJudge.Dns(Dns(null, 0, 0), Dns(20)));
        }

        static Outcome Download(double? a, double? b, double? c, double? d) => OutcomeJudge.Download(new[] { a, b }, new[] { c, d });

        [Fact]
        public void Download_needs_20_percent_on_average()
        {
            Assert.Equal(Outcome.Improved, Download(100, 100, 121, 121));
            Assert.Equal(Outcome.Improved, Download(100, 100, 100, 140));
            Assert.Equal(Outcome.NoChange, Download(100, 100, 119, 119));
            Assert.Equal(Outcome.NoChange, Download(0, 0, 0, 0));
        }

        [Fact]
        public void Download_with_a_missing_value_is_unmeasured()
        {
            Assert.Equal(Outcome.ChangedUnmeasured, Download(100, 100, null, 120));
            Assert.Equal(Outcome.ChangedUnmeasured, Download(null, 100, 200, 200));
            Assert.Equal(Outcome.ChangedUnmeasured, OutcomeJudge.Download(new double?[] { 100 }, new double?[] { 200, 200 }));
            Assert.Equal(Outcome.ChangedUnmeasured, OutcomeJudge.Download(new double?[0], new double?[0]));
        }
    }
}
