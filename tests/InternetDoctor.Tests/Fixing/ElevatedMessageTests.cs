using System;
using System.Linq;
using System.Text;
using InternetDoctor.Fixing;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class ElevatedMessageTests
    {
        static ElevatedMessage? Parse(string json) => ElevatedMessage.TryParse(Encoding.UTF8.GetBytes(json));

        static ElevatedMessage RoundTrip(ElevatedMessage m)
        {
            var line = m.ToLine();
            Assert.Single(line, b => b == '\n');
            Assert.Equal((byte)'\n', line.Last());
            return ElevatedMessage.TryParse(line.Take(line.Length - 1).ToArray())!;
        }

        [Theory]
        [InlineData(0, false, null)]
        [InlineData(1, true, "오류\n둘째 줄")]
        [InlineData(2, false, "x")]
        public void Result_round_trips(int status, bool restored, string? error)
        {
            var read = RoundTrip(ElevatedMessage.From(new OpResult("sharing|0", (OpStatus)status, restored, error)));
            Assert.Equal(new OpResult("sharing|0", (OpStatus)status, restored, error?.Replace("\n", "")), read.Result());
            Assert.False(read.IsEnd);
            Assert.Null(read.AppList());
        }

        [Fact]
        public void End_round_trips()
        {
            var read = RoundTrip(ElevatedMessage.End());
            Assert.True(read.IsEnd);
            Assert.Null(read.Result());
        }

        [Fact]
        public void Apps_round_trip_including_an_empty_list()
        {
            Assert.Equal(new[] { new AppUsage("크롬", 12.5), new AppUsage("b", 1) },
                RoundTrip(ElevatedMessage.From(new[] { new AppUsage("크롬", 12.5), new AppUsage("b", 1) })).AppList());
            Assert.Empty(RoundTrip(ElevatedMessage.From(new AppUsage[0])).AppList()!);
        }

        [Fact]
        public void Longest_legal_result_fits_in_one_line()
        {
            var line = ElevatedMessage.From(new OpResult(new string('"', 512), OpStatus.Failed, false, new string('한', 100_000))).ToLine();
            Assert.InRange(line.Length, 1, ElevatedClient.MaxLineBytes);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"op\":")]
        public void Broken_json_is_no_message(string json) => Assert.Null(Parse(json));

        [Theory]
        [InlineData("{}")]
        [InlineData("[1]")]
        [InlineData("{\"op\":\"sharing|0\"}")]
        [InlineData("{\"op\":\"sharing|0\",\"status\":\"Great\"}")]
        [InlineData("{\"op\":\"sharing|0\",\"status\":\"0\"}")]
        [InlineData("{\"status\":\"Applied\"}")]
        public void Incomplete_result_is_no_result(string json) => Assert.Null(Parse(json)?.Result());

        /// <summary>받는 쪽도 이름을 믿지 않는다.</summary>
        [Fact]
        public void Received_names_and_numbers_are_checked()
        {
            var apps = Parse("{\"apps\":[{\"name\":\"a\\u0007\\u202Eb\",\"mbps\":2},{\"name\":\"\\u0001\",\"mbps\":2},{\"name\":\"neg\",\"mbps\":-1},{\"name\":\"big\",\"mbps\":INF},"
                + "{\"name\":\"" + new string('n', 500) + "\",\"mbps\":1},{\"name\":\"c\",\"mbps\":1},{\"name\":\"d\",\"mbps\":1}]}")!.AppList()!;
            Assert.Equal(new[] { "ab", new string('n', ElevatedMessage.MaxNameLength), "c" }, apps.Select(a => a.Name));
        }

        [Theory]
        [InlineData("a\r\nb\tc\0", "abc")]
        [InlineData("  x  ", "x")]
        [InlineData("\ud83d\ude00", "\ud83d\ude00")]
        [InlineData(null, "")]
        public void Clean_keeps_only_printable_text(string? text, string expected) => Assert.Equal(expected, ElevatedMessage.Clean(text, 10));

        /// <summary>짝이 없는 반쪽은 InlineData로 넘기면 다른 글자로 바뀌므로 따로 시험한다.</summary>
        [Fact]
        public void Clean_drops_half_characters()
        {
            Assert.Equal("a", ElevatedMessage.Clean("a\ud83d", 10));
            Assert.Equal("a", ElevatedMessage.Clean("\ude00a", 10));
        }

        [Fact]
        public void Clean_does_not_cut_a_character_in_half() => Assert.Equal("a", ElevatedMessage.Clean("a\ud83d\ude00", 2));
    }
}
