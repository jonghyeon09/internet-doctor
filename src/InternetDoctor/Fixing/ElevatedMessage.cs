using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>권한 쪽이 보내는 한 줄(JSON). 작업 결과, 앱 목록, 끝 중 하나다. 받는 쪽은 내용을 믿지 않고 검사해서 꺼낸다.</summary>
    [DataContract]
    internal sealed class ElevatedMessage
    {
        public const int MaxNameLength = 64;
        const int MaxErrorLength = 200;

        [DataMember(Name = "op", EmitDefaultValue = false)] string? _op;
        [DataMember(Name = "status", EmitDefaultValue = false)] string? _status;
        [DataMember(Name = "restored", EmitDefaultValue = false)] bool _restored;
        [DataMember(Name = "error", EmitDefaultValue = false)] string? _error;
        [DataMember(Name = "apps", EmitDefaultValue = false)] AppEntry[]? _apps;
        [DataMember(Name = "done", EmitDefaultValue = false)] bool _done;

        [DataContract]
        sealed class AppEntry
        {
            [DataMember(Name = "name")] public string? Name;
            [DataMember(Name = "mbps")] public double Mbps;
        }

        public static ElevatedMessage From(OpResult result) => new ElevatedMessage
        {
            _op = result.Op,
            _status = result.Status.ToString(),
            _restored = result.Restored,
            _error = result.Error == null ? null : Clean(result.Error, MaxErrorLength),
        };

        public static ElevatedMessage From(IReadOnlyList<AppUsage> apps) => new ElevatedMessage
        {
            _apps = apps.Select(a => new AppEntry { Name = Clean(a.Name, MaxNameLength), Mbps = a.Mbps }).ToArray(),
        };

        public static ElevatedMessage End() => new ElevatedMessage { _done = true };

        public bool IsEnd => _done;

        /// <summary>작업 결과가 아니거나 빠진 값이 있으면 null.</summary>
        public OpResult? Result()
        {
            if (_op == null || !Enum.GetNames(typeof(OpStatus)).Contains(_status)) return null;
            var status = (OpStatus)Enum.Parse(typeof(OpStatus), _status);
            return new OpResult(_op, status, _restored, _error == null ? null : Clean(_error, MaxErrorLength));
        }

        /// <summary>앱 목록이 아니면 null. 이름이 없거나 값이 이상한 앱은 뺀다.</summary>
        public IReadOnlyList<AppUsage>? AppList() => _apps?
            .Where(a => a != null && a.Mbps >= 0 && !double.IsInfinity(a.Mbps))
            .Select(a => new AppUsage(Clean(a.Name, MaxNameLength), a.Mbps))
            .Where(a => a.Name.Length > 0)
            .Take(AppUsageProbe.MaxApps).ToList();

        /// <summary>줄바꿈까지 포함한 UTF-8. JSON 안의 줄바꿈은 항상 기호로 바뀐다.</summary>
        public byte[] ToLine()
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ElevatedMessage)).WriteObject(stream, this);
                stream.WriteByte((byte)'\n');
                return stream.ToArray();
            }
        }

        /// <summary>읽을 수 없는 줄이면 null.</summary>
        public static ElevatedMessage? TryParse(byte[] line)
        {
            try
            {
                using (var stream = new MemoryStream(line))
                    return (ElevatedMessage?)new DataContractJsonSerializer(typeof(ElevatedMessage)).ReadObject(stream);
            }
            catch (Exception) { return null; }
        }

        /// <summary>줄바꿈, 글자 방향을 바꾸는 기호, 짝이 없는 반쪽 글자를 빼고 길이를 줄인다.</summary>
        internal static string Clean(string? text, int maxLength)
        {
            var kept = new StringBuilder();
            for (int i = 0; text != null && i < text.Length; i++)
            {
                int size = char.IsSurrogatePair(text, i) ? 2 : 1;
                if (kept.Length + size > maxLength) break;
                if (IsPrintable(CharUnicodeInfo.GetUnicodeCategory(text, i))) kept.Append(text, i, size);
                i += size - 1;
            }
            return kept.ToString().Trim();
        }

        static bool IsPrintable(UnicodeCategory c) => c != UnicodeCategory.Control && c != UnicodeCategory.Format && c != UnicodeCategory.Surrogate
            && c != UnicodeCategory.LineSeparator && c != UnicodeCategory.ParagraphSeparator;
    }
}
