using System.Linq;
using System.Net;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Probes
{
    public class DnsPacketTests
    {
        // 질의를 응답으로 바꾼다: QR=1, RCODE 지정, 필요하면 A 레코드 하나 추가
        static byte[] Reply(ushort id, int rcode, string host = "example.com", string? a = null)
        {
            var q = DnsPacket.BuildQuery(id, host).ToList();
            q[2] = (byte)(0x80 | (q[2] & 0x7F));
            q[3] = (byte)((q[3] & 0xF0) | rcode);
            if (a != null)
            {
                q[7] = 1; // ANCOUNT
                q.AddRange(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4 });
                q.AddRange(IPAddress.Parse(a).GetAddressBytes());
            }
            return q.ToArray();
        }

        [Fact]
        public void Query_layout()
        {
            var q = DnsPacket.BuildQuery(0x1234, "a.bc");
            Assert.Equal(new byte[] { 0x12, 0x34, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }, q.Take(12).ToArray());
            Assert.Equal(new byte[] { 1, (byte)'a', 2, (byte)'b', (byte)'c', 0, 0, 1, 0, 1 }, q.Skip(12).ToArray());
        }

        [Fact] public void Same_id_is_answer() => Assert.True(DnsPacket.IsAnswer(Reply(7, 0), 7));
        [Fact] public void Other_id_is_not() => Assert.False(DnsPacket.IsAnswer(Reply(7, 0), 8));
        [Fact] public void Short_is_not() => Assert.False(DnsPacket.IsAnswer(new byte[11], 0));
        [Fact] public void Servfail_is_not() => Assert.False(DnsPacket.IsAnswer(Reply(7, 2), 7));
        [Fact] public void Nxdomain_is_answer() => Assert.True(DnsPacket.IsAnswer(Reply(7, 3), 7));
        [Fact] public void Query_itself_is_not_a_reply() => Assert.False(DnsPacket.IsAnswer(DnsPacket.BuildQuery(7, "example.com"), 7));

        [Fact] public void FirstA_reads_address() => Assert.Equal(IPAddress.Parse("93.184.216.34"), DnsPacket.FirstA(Reply(7, 0, a: "93.184.216.34"), 7));
        [Fact] public void FirstA_none_without_answers() => Assert.Null(DnsPacket.FirstA(Reply(7, 0), 7));
        [Fact] public void FirstA_none_for_wrong_id() => Assert.Null(DnsPacket.FirstA(Reply(7, 0, a: "1.2.3.4"), 8));
        [Fact] public void FirstA_survives_truncated() => Assert.Null(DnsPacket.FirstA(Reply(7, 0, a: "1.2.3.4").Take(40).ToArray(), 7));
    }
}
