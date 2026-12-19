using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using InternetDoctor.Model;

namespace InternetDoctor.Fixing
{
    /// <summary>RestoreOp은 바꾸기 전, AppliedOp은 바꾼 뒤의 정확한 상태를 만드는 작업이다(DNS는 둘 다 RestoreDns).</summary>
    internal sealed record UndoEntry(ProblemId Id, string RestoreOp, string AppliedOp, DateTime At);

    /// <summary>Damaged면 읽지 못한 것이 있다. Entries에는 읽을 수 있었던 항목만 있다.</summary>
    internal sealed record UndoLoad(IReadOnlyList<UndoEntry> Entries, bool Damaged);

    internal enum UndoCheck { Ready, ChangedElsewhere, AdapterMissing }

    /// <summary>되돌리기 정보를 undo.json에 둔다.</summary>
    internal sealed class UndoStore
    {
        static readonly UndoEntry[] None = new UndoEntry[0];
        readonly string _folder;

        public UndoStore(string folder) { _folder = folder; }

        string PathOf(string name) => Path.Combine(_folder, name);
        string UndoFile => PathOf("undo.json");

        /// <summary>파일을 바꾸거나 지우지 않는다. 파일이 없으면 비어 있는 것이고 손상이 아니다.</summary>
        public UndoLoad Load()
        {
            List<Row?>? rows;
            try
            {
                using (var file = File.OpenRead(UndoFile)) rows = Serializer().ReadObject(file) as List<Row?>;
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException) { return new UndoLoad(None, false); }
            catch (Exception) { return new UndoLoad(None, true); }

            if (rows == null) return new UndoLoad(None, true);
            var entries = rows.Select(ToEntry).ToList();
            return new UndoLoad(entries.Where(e => e != null).Select(e => e!).ToList(), entries.Contains(null));
        }

        /// <summary>파일 전체를 entries로 바꾼다. 지금 파일이 손상되었으면 지우지 않고 옆으로 옮겨 둔다.</summary>
        public void Save(IReadOnlyList<UndoEntry> entries)
        {
            if (!entries.All(IsValid)) throw new ArgumentException("undo entry cannot be loaded again", nameof(entries));
            Directory.CreateDirectory(_folder);
            string temp = PathOf("undo.json.tmp");
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Serializer().WriteObject(file, entries.Select(ToRow).ToList());
                file.Flush(true); // 바꿔 넣기 전에 디스크까지 쓴다
            }
            if (Load().Damaged) File.Move(UndoFile, FreeDamagedPath());
            if (File.Exists(UndoFile)) File.Replace(temp, UndoFile, null);
            else File.Move(temp, UndoFile);
        }

        string FreeDamagedPath()
        {
            string path = PathOf("undo.damaged.json");
            for (int i = 2; File.Exists(path); i++) path = PathOf($"undo.damaged.{i.ToString(CultureInfo.InvariantCulture)}.json");
            return path;
        }

        /// <summary>같은 문제(DNS는 같은 어댑터)를 다시 고치면 처음 원래 값은 두고 나머지만 새것으로 바꾼다.</summary>
        public static IReadOnlyList<UndoEntry> Merge(IReadOnlyList<UndoEntry> existing, IReadOnlyList<UndoEntry> added)
        {
            var merged = existing.ToList();
            foreach (var entry in added)
            {
                int same = merged.FindIndex(e => Target(e).Equals(Target(entry)));
                if (same < 0) merged.Add(entry);
                else merged[same] = entry with { RestoreOp = merged[same].RestoreOp };
            }
            return merged;
        }

        static (ProblemId, string?) Target(UndoEntry e) => (e.Id, (FixOp.TryParse(e.RestoreOp) as RestoreDns)?.AdapterId);

        /// <summary>지금 값이 우리가 바꾼 그대로일 때만 Ready다. 이미 원래 값이거나 읽지 못해도 ChangedElsewhere다.</summary>
        public static UndoCheck Check(UndoEntry e, ISettings s)
        {
            var restore = FixOp.TryParse(e.RestoreOp);
            var applied = FixOp.TryParse(e.AppliedOp);
            if (restore == null || applied == null) return UndoCheck.ChangedElsewhere;
            try
            {
                if (restore is RestoreDns dns && !s.AdapterExists(dns.AdapterId)) return UndoCheck.AdapterMissing;
                return !restore.IsCurrent(s) && applied.IsCurrent(s) ? UndoCheck.Ready : UndoCheck.ChangedElsewhere;
            }
            catch (Exception) { return UndoCheck.ChangedElsewhere; }
        }

        /// <summary>두 작업이 모두 그 문제의 것이어야 한다.</summary>
        static bool IsValid(UndoEntry e)
        {
            var restore = FixOp.TryParse(e.RestoreOp);
            var applied = FixOp.TryParse(e.AppliedOp);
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
            new Row { Id = e.Id.ToString(), RestoreOp = e.RestoreOp, AppliedOp = e.AppliedOp, At = e.At.ToString("o", CultureInfo.InvariantCulture) };

        static UndoEntry? ToEntry(Row? row)
        {
            if (row?.RestoreOp == null || row.AppliedOp == null) return null;
            if (!Enum.TryParse(row.Id, out ProblemId id) || id.ToString() != row.Id) return null;
            if (!DateTime.TryParseExact(row.At, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) return null;
            var entry = new UndoEntry(id, row.RestoreOp, row.AppliedOp, at);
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
        }
    }
}
