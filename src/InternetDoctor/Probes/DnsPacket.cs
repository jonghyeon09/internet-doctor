using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace InternetDoctor.Probes
{
    internal static class DnsPacket
    {
        public static byte[] BuildQuery(ushort id, string host)
        {
            var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in host.Split('.'))
            {
                var bytes = Encoding.ASCII.GetBytes(label);
                b.Add((byte)bytes.Length);
                b.AddRange(bytes);
            }
            b.AddRange(new byte[] { 0, 0, 1, 0, 1 }); // 이름 끝, 종류 A, 클래스 IN
            return b.ToArray();
        }

        /// <summary>같은 id의 응답이고 RCODE가 0(정상) 또는 3(없는 이름)이면 true.</summary>
        public static bool IsAnswer(byte[] reply, ushort id)
        {
            if (reply.Length < 12) return false;
            if (reply[0] != (byte)(id >> 8) || reply[1] != (byte)id) return false;
            if ((reply[2] & 0x80) == 0) return false;
            int rcode = reply[3] & 0x0F;
            return rcode == 0 || rcode == 3;
        }

        /// <summary>응답에서 첫 A 레코드 주소. 없거나 깨졌으면 null.</summary>
        public static IPAddress? FirstA(byte[] reply, ushort id)
        {
            if (!IsAnswer(reply, id)) return null;
            int qd = (reply[4] << 8) | reply[5];
            int an = (reply[6] << 8) | reply[7];
            int pos = 12;
            for (int i = 0; i < qd; i++)
            {
                pos = SkipName(reply, pos);
                if (pos < 0) return null;
                pos += 4;
            }
            for (int i = 0; i < an; i++)
            {
                pos = SkipName(reply, pos);
                if (pos < 0 || pos + 10 > reply.Length) return null;
                int type = (reply[pos] << 8) | reply[pos + 1];
                int len = (reply[pos + 8] << 8) | reply[pos + 9];
                pos += 10;
                if (pos + len > reply.Length) return null;
                if (type == 1 && len == 4)
                    return new IPAddress(new[] { reply[pos], reply[pos + 1], reply[pos + 2], reply[pos + 3] });
                pos += len;
            }
            return null;
        }

        static int SkipName(byte[] p, int pos)
        {
            while (pos < p.Length)
            {
                int len = p[pos];
                if (len == 0) return pos + 1;
                if ((len & 0xC0) == 0xC0) return pos + 2 <= p.Length ? pos + 2 : -1;
                pos += 1 + len;
            }
            return -1;
        }
    }
}
