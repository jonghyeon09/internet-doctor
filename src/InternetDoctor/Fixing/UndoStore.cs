using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Xml;
using InternetDoctor.Model;

namespace InternetDoctor.Fixing
{
    /// <summary>RestoreOp은 바꾸기 전, AppliedOp은 바꾼 뒤의 정확한 상태를 만드는 작업이다(DNS는 둘 다 RestoreDns).
    /// Confirmed는 적용이 끝난 것을 확인했는지다. 바꾸기 전에 false로 저장하고 성공하면 true로 다시 저장한다.
    /// ProxyServer는 RestoreOp을 읽을 때의 프록시 주소로 프록시 항목에만 있다. null이면(예전 파일) 주소를 비교하지 않는다.
    /// 계정 정보가 들어 있을 수 있으므로 기록이나 화면에 쓰지 않는다.</summary>
    internal sealed record UndoEntry(ProblemId Id, string RestoreOp, string AppliedOp, DateTime At, bool Confirmed, string? ProxyServer = null);

    /// <summary>Damaged면 내용이 잘못된 것이 있고 Entries에는 읽을 수 있었던 항목만 있다.
    /// Unreadable이면 파일을 열지 못해 내용을 모르는 것이고, 그동안은 저장할 수 없다.</summary>
    internal sealed record UndoLoad(IReadOnlyList<UndoEntry> Entries, bool Damaged, bool Unreadable = false);

    internal enum UndoCheck { Ready, ChangedElsewhere, AdapterMissing }

    /// <summary>되돌리기 정보를 undo.json에 둔다.</summary>
    internal sealed class UndoStore
    {
        const int OpenAttempts = 4, OpenRetryMs = 100;
        internal const int MaxProxyServerLength = 2048;
        static readonly UndoEntry[] None = new UndoEntry[0];
        readonly string _folder;

        public UndoStore(string folder) { _folder = folder; }

        string PathOf(string name) => Path.Combine(_folder, name);
        string UndoFile => PathOf("undo.json");
        string TempFile => PathOf("undo.json.tmp");

        /// <summary>파일을 바꾸거나 지우지 않는다. 파일이 없으면 비어 있는 것이고 손상이 아니다.
        /// 바꿔 넣다가 멈추면 undo.json 없이 임시 파일만 남을 수 있으므로, 그때 끝까지 쓴 임시 파일이 있으면 그것을 읽는다.</summary>
        public UndoLoad Load()
        {
            byte[]? content;
            bool isTemp = false;
            try
            {
                content = ReadFile(UndoFile);
                if (content == null)
                {
                    content = ReadFile(TempFile);
                    isTemp = true;
                }
            }
            catch (Exception) { return new UndoLoad(None, false, Unreadable: true); }
            if (content == null) return new UndoLoad(None, false);

            var load = Read(content);
            return isTemp && load.Damaged ? new UndoLoad(None, false) : load; // 쓰다 만 임시 파일
        }

        static UndoLoad Read(byte[] content)
        {
            var rows = Parse(content);
            if (rows == null) return new UndoLoad(None, true);
            var entries = rows.Select(ToEntry).ToList();
            return new UndoLoad(entries.Where(e => e != null).Select(e => e!).ToList(), entries.Contains(null));
        }

        /// <summary>없으면 null. 백신 등이 잠깐 잡고 있을 수 있어 몇 번 다시 연다.</summary>
        static byte[]? ReadFile(string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return File.ReadAllBytes(path); }
                catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException) { return null; }
                catch (Exception e) when (attempt < OpenAttempts && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(OpenRetryMs); }
            }
        }

        /// <summary>목록이 아니거나 끝까지 읽히지 않으면 null.</summary>
        static List<Row?>? Parse(byte[] content)
        {
            try
            {
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(content, XmlDictionaryReaderQuotas.Max))
                {
                    reader.MoveToContent();
                    return reader.GetAttribute("type") == "array" ? Serializer().ReadObject(reader) as List<Row?> : null;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>파일 전체를 entries로 바꾼다. 지금 파일이 손상되었으면 지우지 않고 옆에 남긴다.
        /// 열지 못하는 동안에는 멀쩡한 항목을 덮어쓸 수 있으므로 저장하지 않고 예외를 던진다.</summary>
        public void Save(IReadOnlyList<UndoEntry> entries)
        {
            if (!entries.All(IsValid)) throw new ArgumentException("undo entry cannot be loaded again", nameof(entries));
            var existing = Load();
            if (existing.Unreadable) throw new IOException("undo file cannot be read now");

            Directory.CreateDirectory(_folder);
            // 임시 파일에만 남은 항목을 새로 쓰다가 잃지 않게 먼저 제자리로 옮긴다
            if (existing.Entries.Count > 0 && !File.Exists(UndoFile)) File.Move(TempFile, UndoFile);
            using (var file = new FileStream(TempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Serializer().WriteObject(file, entries.Select(ToRow).ToList());
                file.Flush(true); // 바꿔 넣기 전에 디스크까지 쓴다
            }
            if (File.Exists(UndoFile)) File.Replace(TempFile, UndoFile, existing.Damaged ? FreeDamagedPath() : null);
            else File.Move(TempFile, UndoFile);
        }

        string FreeDamagedPath()
        {
            string path = PathOf("undo.damaged.json");
            for (int i = 2; File.Exists(path); i++) path = PathOf($"undo.damaged.{i.ToString(CultureInfo.InvariantCulture)}.json");
            return path;
        }

        /// <summary>같은 문제(DNS는 같은 어댑터)를 다시 고치면 새것으로 바꾸되, 우리가 바꾼 값에서 이어진 변경이면 처음 원래 값을 둔다.
        /// 확인되지 않은 변경 뒤의 값도 우리가 바꾸다 만 것으로 본다. 그 밖에는 그사이 사용자가 바꾼 값이 새 원래 값이다.</summary>
        public static IReadOnlyList<UndoEntry> Merge(IReadOnlyList<UndoEntry> existing, IReadOnlyList<UndoEntry> added)
        {
            var merged = existing.ToList();
            foreach (var entry in added)
            {
                int same = merged.FindIndex(e => IsSameTarget(e, entry));
                if (same < 0) merged.Add(entry);
                else merged[same] = Continues(merged[same], entry) ? entry with { RestoreOp = merged[same].RestoreOp, ProxyServer = merged[same].ProxyServer } : entry;
            }
            return merged;
        }

        static bool Continues(UndoEntry old, UndoEntry added) =>
            !old.Confirmed || (FixOp.TryParse(old.AppliedOp)?.Encode() is string applied && applied == FixOp.TryParse(added.RestoreOp)?.Encode());

        /// <summary>같은 설정(DNS는 같은 어댑터)의 항목인지.</summary>
        public static bool IsSameTarget(UndoEntry a, UndoEntry b) => Target(a).Equals(Target(b));

        static (ProblemId, string?) Target(UndoEntry e) => (e.Id, (FixOp.TryParse(e.RestoreOp) as RestoreDns)?.AdapterId);

        /// <summary>지금 값이 우리가 바꾼 그대로면 Ready다. 확인되지 않은 변경은 절반만 되었을 수 있으므로 원래 값이 아니기만 하면 Ready다.
        /// 이미 원래 값이거나 읽지 못하면 ChangedElsewhere다.</summary>
        public static UndoCheck Check(UndoEntry e, ISettings s)
        {
            var restore = FixOp.TryParse(e.RestoreOp);
            var applied = FixOp.TryParse(e.AppliedOp);
            if (restore == null || applied == null) return UndoCheck.ChangedElsewhere;
            try
            {
                if (restore is RestoreDns dns && !s.AdapterExists(dns.AdapterId)) return UndoCheck.AdapterMissing;
                if (restore.IsCurrent(s)) return UndoCheck.ChangedElsewhere;
                if (e.ProxyServer != null && s.ReadProxyServer() != e.ProxyServer) return UndoCheck.ChangedElsewhere; // 켜면 쓴 적 없는 주소가 켜진다
                return applied.IsCurrent(s) || !e.Confirmed ? UndoCheck.Ready : UndoCheck.ChangedElsewhere;
            }
            catch (Exception) { return UndoCheck.ChangedElsewhere; }
        }

        /// <summary>파일에 적고 다시 믿을 수 있는 프록시 주소인지.</summary>
        internal static bool IsStorableProxyServer(string server) => server.Length <= MaxProxyServerLength && !server.Any(char.IsControl);

        /// <summary>두 작업이 모두 그 문제의 것이어야 한다.</summary>
        static bool IsValid(UndoEntry e)
        {
            var restore = FixOp.TryParse(e.RestoreOp);
            var applied = FixOp.TryParse(e.AppliedOp);
            if (e.ProxyServer != null && (e.Id != ProblemId.Proxy || !IsStorableProxyServer(e.ProxyServer))) return false;
            switch (e.Id)
            {
                case ProblemId.Dns: return restore is RestoreDns r && applied is RestoreDns a && r.AdapterId == a.AdapterId;
                case ProblemId.Proxy: return restore is SetProxyEnabled && applied is SetProxyEnabled;
                case ProblemId.AutoTuning: return restore is SetAutoTuning && applied is SetAutoTuning;
                case ProblemId.UpdateSharing: return restore is SetUpdateSharing && applied is SetUpdateSharing;
                default: return false;
            }
        }

        static DataContractJsonSerializer Serializer() => new DataContractJsonSerializer(typeof(List<Row>));

        static Row ToRow(UndoEntry e) =>
            new Row { Id = e.Id.ToString(), RestoreOp = e.RestoreOp, AppliedOp = e.AppliedOp, At = e.At.ToString("o", CultureInfo.InvariantCulture), Confirmed = e.Confirmed, ProxyServer = e.ProxyServer };

        static UndoEntry? ToEntry(Row? row)
        {
            if (row?.RestoreOp == null || row.AppliedOp == null) return null;
            if (!Enum.TryParse(row.Id, out ProblemId id) || id.ToString() != row.Id) return null;
            if (!DateTime.TryParseExact(row.At, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) return null;
            var entry = new UndoEntry(id, row.RestoreOp, row.AppliedOp, at, row.Confirmed, row.ProxyServer);
            return IsValid(entry) ? entry : null;
        }

        /// <summary>파일의 한 줄. 문제는 번호가 아닌 이름으로 적어 순서가 바뀌어도 읽힌다.</summary>
        [DataContract]
        sealed class Row
        {
            [DataMember(Order = 0)] public string? Id { get; set; }
            [DataMember(Order = 1)] public string? RestoreOp { get; set; }
            [DataMember(Order = 2)] public string? AppliedOp { get; set; }
            [DataMember(Order = 3)] public string? At { get; set; }
            [DataMember(Order = 4)] public bool Confirmed { get; set; }
            [DataMember(Order = 5, EmitDefaultValue = false)] public string? ProxyServer { get; set; }
        }
    }
}
