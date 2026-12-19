using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Scanning;
using InternetDoctor.Ui;
using Xunit;

namespace InternetDoctor.Tests.Ui
{
    /// <summary>정해 준 답만 주는 IDoctor. 부른 순서를 남긴다.</summary>
    internal sealed class StubDoctor : IDoctor
    {
        public readonly List<string> Calls = new List<string>();
        public Func<UndoLoad> Undoable = () => new UndoLoad(new UndoEntry[0], false);
        /// <summary>지금 바로 되돌릴 수 있는 항목.</summary>
        public Func<UndoEntry, bool> IsReady = _ => true;
        public bool IsAdapterMissing;
        public Func<bool> Wifi = () => false;
        public IProgress<ProblemId>? Remeasuring;
        public Func<Func<Task<bool>>, IProgress<ScanStage>, CancellationToken, Task<Report>> OnScan = (_, __, ___) => Task.FromResult(Reports.Fixable());
        public Func<IReadOnlyList<ProblemId>, CancellationToken, Task<FixRun>> OnFix = (_, __) => Task.FromResult(Runs.Of());
        public Func<CancellationToken, Task<FixRun>> OnUndo = _ => Task.FromResult(Runs.Of());
        public Func<CancellationToken, Task<ElevatedReply>> OnFindApp = _ => throw new InvalidOperationException("not set");

        public int Count(string call) => Calls.Count(c => c == call);
        public UndoState LoadUndo() { Calls.Add("load"); return Runs.State(Undoable(), IsReady) with { IsAdapterMissing = IsAdapterMissing }; }
        public bool HasWifi() => Wifi();
        public Task<Report> ScanAsync(Func<Task<bool>> confirm, IProgress<ScanStage> progress, CancellationToken ct) { Calls.Add("scan"); return OnScan(confirm, progress, ct); }
        public Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId> remeasuring, CancellationToken ct) { Calls.Add("fix"); Remeasuring = remeasuring; return OnFix(chosen, ct); }
        public Task<FixRun> UndoAsync(CancellationToken ct) { Calls.Add("undo"); return OnUndo(ct); }
        public Task<ElevatedReply> FindAppAsync(CancellationToken ct) { Calls.Add("app"); return OnFindApp(ct); }
        public Task DrainAsync() { Calls.Add("drain"); return Task.CompletedTask; }
    }

    internal static class Runs
    {
        public static readonly UndoLoad Unreadable = new UndoLoad(new UndoEntry[0], false, true);
        public static UndoState State(UndoLoad file, Func<UndoEntry, bool>? isReady = null) => new UndoState(file, file.Entries.Where(isReady ?? (_ => true)).ToList());
        public static FixRun Offline(FixRun run, bool wasOnline = true) => run with { StillOffline = true, WasOnline = wasOnline };
        public static FixRun Skipping(FixRun run, ProblemId id, UndoCheck check = UndoCheck.ChangedElsewhere) => run with { Skipped = new[] { (id, check) } };
        /// <summary>창이 없는 시험에서 시작이 끝날 때까지 기다린다.</summary>
        public static MainViewModel Started(MainViewModel model)
        {
            Assert.True(Task.Run(() => model.StartAsync()).Wait(10000));
            return model;
        }
        /// <summary>고쳐졌거나 확실히 되돌려진 것이 아닌 결과가 하나라도 있으면 설정이 바뀐 것으로 본다.</summary>
        public static FixRun Of(params FixResult[] results) => new FixRun(false, false, false, results, new (ProblemId, UndoCheck)[0],
            MayHaveChanged: results.Any(r => r.Outcome != Outcome.Failed && r.Outcome != Outcome.RolledBack));
        public static FixResult Item(ProblemId id, Outcome outcome, string? before = null, string? after = null, bool isDead = false) => new FixResult(id, outcome, before, after, isDead);
        public static UndoLoad Undo(params ProblemId[] ids) => new UndoLoad(ids.Select(id => Entry(id, true)).ToList(), false);
        public static UndoLoad Unconfirmed(params ProblemId[] ids) => new UndoLoad(ids.Select(id => Entry(id, false)).ToList(), false);
        static UndoEntry Entry(ProblemId id, bool confirmed) => new UndoEntry(id, "sharing|3", "sharing|0", new DateTime(2026, 12, 18), confirmed);
    }

    /// <summary>진짜 판정 코드로 만든 검사 결과.</summary>
    internal static class Reports
    {
        static readonly DateTime At = new DateTime(2026, 12, 19, 14, 5, 0);
        public static Report Of(Measurements m) => ReportJudge.Build(m, At);
        public static Report Pc(Measurements m, Func<PcState, PcState> change) => Of(m with { Pc = change(m.Pc) });

        public static Report Healthy() => Of(Fakes.HealthyWired());
        public static Report Fixable()
        {
            var m = Fakes.HealthyWired();
            return Of(m with
            {
                Dns = m.Dns with { Current = new DnsServerResult("current", 10, 10, 84.3) },
                Pc = m.Pc with { Sharing = new UpdateSharing(3, 3, false), AutoTuning = new AutoTuningInfo("disabled", false) },
            });
        }
        public static Report Laptop()
        {
            var r = Fixable();
            return Of(r.Data with { Pc = r.Data.Pc with { IsLaptop = true } });
        }
        /// <summary>names와 web은 그래도 인터넷이 되는지. false면 정말 안 되는 것을 확인했고, null이면 알 수 없다.</summary>
        public static Report DeadDns(bool? names = false)
        {
            var m = Fakes.HealthyWired();
            return Of(m with { NamesResolve = names, Dns = m.Dns with { Current = new DnsServerResult("current", 10, 0, null) } });
        }
        public static Report DeadProxy(bool? web = false) => Pc(Fakes.HealthyWired() with { WebWorks = web }, pc => pc with { Proxy = new ProxyInfo(true, "203.0.113.77:8080", false, false) });
        public static Report WeakWifi() => Pc(Fakes.HealthyWifi(), pc => pc with { Wifi = new WifiInfo(32, true, false) });
        public static Report SlowWifi24()
        {
            var m = Fakes.HealthyWifi();
            return Of(m with { Pc = m.Pc with { Wifi = new WifiInfo(80, true, false) }, Path = m.Path with { Gateway = new PingStats(50, 50, 48), IspHop = new PingStats(50, 50, 52), Anchor = new PingStats(50, 50, 58) } });
        }
        public static Report SlowRouter(bool wifi)
        {
            var m = wifi ? Fakes.HealthyWifi() : Fakes.HealthyWired();
            return Of(m with { Path = m.Path with { Gateway = new PingStats(50, 50, 48), IspHop = new PingStats(50, 50, 52), Anchor = new PingStats(50, 50, 58) } });
        }
        public static Report SlowIsp()
        {
            var m = Fakes.HealthyWired();
            return Of(m with { Path = m.Path with { IspHop = new PingStats(50, 50, 70), Anchor = new PingStats(50, 50, 76) } });
        }
        public static Report SlowSites()
        {
            var m = Fakes.HealthyWired();
            return Of(m with { Sites = m.Sites.Select(s => s with { ConnectMs = 900 }).ToList() });
        }
        public static Report OneSlowSite()
        {
            var m = Fakes.HealthyWired();
            return Of(m with { Sites = new[] { new SiteMeasure("www.naver.com", 900), new SiteMeasure("www.google.com", 20) } });
        }
        public static Report Unknown()
        {
            var m = Fakes.HealthyWired();
            return Of(m with { Path = m.Path with { Gateway = new PingStats(50, 0, null) } });
        }
        public static Report Offline(bool routerReplies, bool? wifi = false)
        {
            var m = wifi == true ? Fakes.HealthyWifi() : Fakes.HealthyWired();
            if (wifi == null) m = m with { Pc = m.Pc with { Adapter = null } };
            return Of(m with
            {
                Path = new PathMeasure(new PingStats(50, routerReplies ? 50 : 0, routerReplies ? 1 : (double?)null), null, false, new PingStats(50, 0, null), false),
                Dns = new DnsMeasure(new DnsServerResult("current", 10, 0, null), new DnsServerResult[0]),
                DownloadMbps = null, Sites = new SiteMeasure[0],
            });
        }
        public static Report Vpn() => Of(Fakes.HealthyWired() with { DownloadMbps = 4, Pc = Fakes.HealthyWired().Pc with { VpnActive = true } });
        public static Report AppUsage() => Pc(Fakes.HealthyWired(), pc => pc with { UsageMbps = 38.2 });
        public static Report Cable() => Pc(Fakes.HealthyWired(), pc => pc with { Adapter = pc.Adapter! with { LinkMbps = 100 } });
        public static Report WifiDenied() => Pc(Fakes.HealthyWifi(), pc => pc with { Wifi = new WifiInfo(null, null, true) });
        /// <summary>고칠 수 있는 문제 네 가지가 있지만 모두 안내만 하는 PC.</summary>
        public static Report Managed()
        {
            var r = Fixable();
            return Of(r.Data with { Pc = r.Data.Pc with { IsManaged = true, Proxy = new ProxyInfo(true, "203.0.113.77:8080", false, false) } });
        }
        public static Report ProfileDns(bool dead)
        {
            var r = ManualDns(dead);
            return Of(r.Data with { Pc = r.Data.Pc with { Adapter = r.Data.Pc.Adapter! with { Dns = r.Data.Pc.Adapter.Dns with { PerProfile = true } } } });
        }
        public static Report ManualDns(bool dead)
        {
            var r = dead ? DeadDns() : Fixable();
            return Of(r.Data with { Pc = r.Data.Pc with { Adapter = r.Data.Pc.Adapter! with { Dns = new DnsConfig(new[] { "203.0.113.53" }, new string[0], true, false, false) } } });
        }
        public static Report SharingMode(int? mode) => Pc(Fakes.HealthyWired(), pc => pc with { Sharing = new UpdateSharing(3, mode, false) });

        public static IEnumerable<Report> All() => new[]
        {
            Healthy(), Fixable(), Laptop(), DeadDns(), DeadProxy(), WeakWifi(), SlowWifi24(), SlowRouter(true), SlowRouter(false), SlowIsp(), SlowSites(),
            OneSlowSite(), Unknown(), Offline(true), Offline(false), Offline(false, true), Offline(false, null), Vpn(), AppUsage(), Cable(), WifiDenied(),
            DeadDns(true), DeadDns(null), DeadProxy(true), DeadProxy(null), Of(DeadDns(true).Data with { Pc = DeadDns().Data.Pc with { IsManaged = true } }),
            Managed(), ManualDns(true), ManualDns(false), ProfileDns(true), ProfileDns(false), SharingMode(99), SharingMode(null),
            Of(Vpn().Data with { Dns = Fixable().Data.Dns }), Of(Fixable().Data with { Pc = Fixable().Data.Pc with { Adapter = null } }),
            Of(Healthy().Data with { DownloadMbps = null }),
        };
    }
}
