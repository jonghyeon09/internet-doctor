using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Tests.Scanning;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>고칠 수 있는 문제 네 가지가 모두 있는 가짜 PC와 그 검사 결과. 파일은 임시 폴더에만 쓴다.</summary>
    internal sealed class FixRig : IDisposable
    {
        public const string Id = FakeSettings.Adapter;
        public const string ToCloudflare = "dnsset|" + Id + "|1.1.1.1,1.0.0.1|dhcp", ToGoogle = "dnsset|" + Id + "|8.8.8.8,8.8.4.4|dhcp",
            ToDhcp = "dnsset|" + Id + "|dhcp|dhcp";
        public static readonly DateTime Now = new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Local), Earlier = Now.AddDays(-1);

        public readonly string Folder = Path.Combine(Path.GetTempPath(), "idt-fix-" + Guid.NewGuid().ToString("N"));
        public readonly FakeSettings Settings = new FakeSettings { AutoTuning = "disabled", SharingMode = 3, ProxyEnabled = true, ProxyServer = "127.0.0.1:9" };
        public readonly FakeElevated Elevated;
        public readonly FakeProbes Probes;
        public Report Report;
        /// <summary>시스템 프록시를 따르는 웹 요청. 기본은 죽은 프록시가 켜져 있는 동안 안 되는 것.</summary>
        public Func<CancellationToken, Task<bool>> Web;
        public int WebCalls;

        public FixRig()
        {
            Elevated = new FakeElevated(Settings);
            var m = Fakes.HealthyWired();
            m = m with
            {
                Pc = m.Pc with
                {
                    Adapter = m.Pc.Adapter! with { Id = Id, Dns = FakeSettings.Automatic },
                    Proxy = new ProxyInfo(true, "127.0.0.1:9", false, false),
                    AutoTuning = new AutoTuningInfo("disabled", false),
                    Sharing = new UpdateSharing(3, 3, false),
                },
                Dns = m.Dns with { Current = new DnsServerResult("current", 10, 10, 84.3) },
            };
            Report = new Report(Overall.Problems, new Dictionary<Segment, SegmentStatus>(), new[]
            {
                new Problem(ProblemId.Dns, true, true, "cloudflare"), new Problem(ProblemId.Proxy, true, true, null),
                new Problem(ProblemId.AutoTuning, true, true, null), new Problem(ProblemId.UpdateSharing, true, true, null),
                new Problem(ProblemId.Cable, false, false, null),
            }, null, m, new double?[] { 100, 100 }, Now);
            Probes = FakeProbes.From(m, 212.4, 211.6);
            Probes.Pc = _ => m.Pc with { Adapter = m.Pc.Adapter! with { Dns = Settings.Dns[Id] } };
            Probes.Dns = _ => m.Dns with { Current = Settings.NamesResolve ? new DnsServerResult("current", 10, 10, 12) : new DnsServerResult("current", 10, 0, null) };
            Probes.Names = _ => Settings.NamesResolve;
            Web = _ => Task.FromResult(!Settings.ProxyEnabled);
        }

        public UndoStore Store => new UndoStore(Folder);
        public string UndoFile => Path.Combine(Folder, "undo.json");
        public IReadOnlyList<UndoEntry> Saved => Store.Load().Entries;

        /// <summary>부를 때마다 새로 만든다. 프로그램을 다시 켠 것과 같다.</summary>
        public FixRunner Runner(string? folder = null) => new FixRunner(Probes, Settings, Elevated, new UndoStore(folder ?? Folder),
            ct => { WebCalls++; return Web(ct); }, () => Now, _ => Task.CompletedTask);

        public Task<FixRun> Fix(params ProblemId[] chosen) => Runner().FixAsync(Report, chosen, CancellationToken.None);
        public Task<FixRun> Fix(CancellationToken ct, params ProblemId[] chosen) => Runner().FixAsync(Report, chosen, ct);
        public Task<FixRun> Undo(CancellationToken ct = default) => Runner().UndoAsync(ct);

        public static UndoEntry Entry(ProblemId id, string restore, string applied, bool confirmed = true) =>
            new UndoEntry(id, restore, applied, Earlier, confirmed);
        public static UndoEntry Fixed(ProblemId id, string restore, string applied, bool confirmed = true) =>
            new UndoEntry(id, restore, applied, Now, confirmed);

        /// <summary>네 가지를 모두 고친 뒤의 상태와 파일.</summary>
        public UndoEntry[] AllFixed()
        {
            foreach (var op in new FixOp[] { new RestoreDns(Id, new[] { "1.1.1.1", "1.0.0.1" }, null), new SetProxyEnabled(false), new SetAutoTuning("normal"), new SetUpdateSharing(0) })
                Settings.Apply(op);
            Settings.Applied.Clear();
            var entries = new[]
            {
                Entry(ProblemId.Dns, ToDhcp, ToCloudflare), Entry(ProblemId.Proxy, "proxy|1", "proxy|0"),
                Entry(ProblemId.AutoTuning, "autotuning|disabled", "autotuning|normal"), Entry(ProblemId.UpdateSharing, "sharing|3", "sharing|0"),
            };
            Store.Save(entries);
            return entries;
        }

        public string[] Applied => Settings.Applied.Select(o => o.Encode()).ToArray();

        /// <summary>임시 파일 자리를 폴더로 막아 저장만 실패하게 한다.</summary>
        public void BlockSaving() => Directory.CreateDirectory(UndoFile + ".tmp");

        public void Dispose() { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
    }
}
