using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;
using InternetDoctor.Scanning;
using Xunit;

namespace InternetDoctor.Tests.Scanning
{
    public class ScanRunnerTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 19, 10, 0, 0);

        sealed class Stages : IProgress<ScanStage>
        {
            public readonly List<ScanStage> List = new List<ScanStage>();
            public void Report(ScanStage value) => List.Add(value);
        }

        static PingStats Ping(double ms) => new PingStats(Thresholds.PingCount, Thresholds.PingCount, ms);
        static Measurements WithGateway(Measurements m, double ms) => m with { Path = m.Path with { Gateway = Ping(ms), IspHop = Ping(ms + 20), Anchor = Ping(ms + 25) } };
        static Measurements WithDownload(Measurements m, double? d) => m with { DownloadMbps = d };
        static Measurements Metered(Measurements m) => m with { Pc = m.Pc with { IsMetered = true } };
        static IReadOnlyList<SiteMeasure> NoSites(Measurements m) => m.Sites.Select(s => s with { ConnectMs = null }).ToList();
        static Measurements Offline(Measurements m) => m with { Path = m.Path with { Online = false }, Sites = NoSites(m) };
        static Measurements DeadDns(bool? names) => Fakes.HealthyWired() with
            { NamesResolve = names, Dns = Fakes.HealthyWired().Dns with { Current = new DnsServerResult("current", 10, 0, null) } };
        static Measurements DeadProxy(bool? web) => Fakes.HealthyWired() with
            { WebWorks = web, Pc = Fakes.HealthyWired().Pc with { Proxy = new ProxyInfo(true, "x:1", false, false) } };
        static Task<bool> Yes() => Task.FromResult(true);

        static Task<Report> Run(FakeProbes p, Func<Task<bool>>? confirm = null, Stages? stages = null, CancellationToken ct = default) =>
            new ScanRunner(p, () => T0).RunAsync(confirm ?? Yes, stages ?? new Stages(), ct);

        /// <summary>첫 검사(Pc, Path, Dns, Sites와 건너뛰지 않았다면 Download) 뒤에 이어진 호출.</summary>
        static string[] Tail(FakeProbes p)
        {
            Assert.True(p.Calls.Count >= 4 && p.Calls.Take(4).SequenceEqual(new[] { "Pc", "Path", "Dns", "Sites" }),
                "first pass: " + string.Join(",", p.Calls));
            bool firstDownload = p.Calls.Count > 4 && p.Calls[4] == "Download";
            return p.Calls.Skip(firstDownload ? 5 : 4).ToArray();
        }

        // ---- 정해진 시험 ----

        [Fact]
        public async Task Healthy_pc_measures_everything_once()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            var stages = new Stages();
            var r = await Run(p, stages: stages);
            Assert.Equal(new[] { "Pc", "Path", "Dns", "Sites", "Download" }, p.Calls);
            Assert.Equal(new[] { ScanStage.Pc, ScanStage.Path, ScanStage.Dns, ScanStage.Sites, ScanStage.Download }, stages.List);
            Assert.Equal(Overall.Healthy, r.Overall);
            Assert.Equal(new double?[] { 200 }, r.Downloads);
            Assert.Equal(T0, r.TakenAt);
        }

        [Fact]
        public async Task Slow_once_then_normal_reports_healthy()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Path = i => WithGateway(Fakes.HealthyWired(), i == 0 ? 30 : 1).Path;
            var stages = new Stages();
            var r = await Run(p, stages: stages);
            Assert.Equal(new[] { "Path" }, Tail(p));
            Assert.Equal(ScanStage.Recheck, stages.List.Last());
            Assert.Equal(1, stages.List.Count(s => s == ScanStage.Recheck));
            Assert.Equal(Overall.Healthy, r.Overall);
            Assert.Equal(SegmentStatus.Normal, r.Segments[Segment.PcRouter]);
        }

        [Fact]
        public async Task Slow_twice_reports_slow()
        {
            var p = FakeProbes.From(WithGateway(Fakes.HealthyWired(), 30));
            var r = await Run(p);
            Assert.Equal(SegmentStatus.Slow, r.Segments[Segment.PcRouter]);
            Assert.Equal(Overall.Problems, r.Overall);
        }

        [Fact]
        public async Task Download_runs_at_most_twice()
        {
            // 다운로드가 계속 낮아 RouterIsp가 계속 느림 → 다시 재지만 두 번을 넘지 않는다.
            var p = FakeProbes.From(Fakes.HealthyWired(), 5);
            var r = await Run(p);
            Assert.Equal(2, p.Count("Download"));
            Assert.Equal(new double?[] { 5, 5 }, r.Downloads);
            Assert.Equal(SegmentStatus.Slow, r.Segments[Segment.RouterIsp]);
        }

        [Fact]
        public async Task Download_never_overlaps_other_probes()
        {
            var p = FakeProbes.From(Fakes.HealthyWired(), 5);
            await Run(p);
            Assert.Equal(1, p.MaxActive);
        }

        [Fact]
        public async Task Metered_and_declined_skips_download()
        {
            var p = FakeProbes.From(Metered(Fakes.HealthyWired()));
            var r = await Run(p, () => Task.FromResult(false));
            Assert.Equal(0, p.Count("Download"));
            Assert.Null(r.Data.DownloadMbps);
            Assert.Empty(r.Downloads);
            Assert.Equal(Overall.Healthy, r.Overall);
        }

        [Fact]
        public async Task Offline_skips_download()
        {
            var p = FakeProbes.From(Offline(Fakes.HealthyWired()));
            var stages = new Stages();
            await Run(p, stages: stages);
            Assert.Equal(0, p.Count("Download"));
            Assert.DoesNotContain(ScanStage.Download, stages.List);
        }

        [Fact]
        public async Task Probe_exception_does_not_abort_scan()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Dns = _ => throw new InvalidOperationException("boom");
            p.Sites = _ => throw new InvalidOperationException("boom");
            p.Download = _ => throw new InvalidOperationException("boom");
            var r = await Run(p);
            Assert.Null(r.Data.DownloadMbps);
            Assert.Empty(r.Data.Sites);
            Assert.Equal(0, r.Data.Dns.Current.Asked);
            Assert.Equal(1, p.Count("Download"));
        }

        [Fact]
        public async Task Cancel_throws_OperationCanceled()
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(FakeProbes.From(Fakes.HealthyWired()), ct: cts.Token));
        }

        // ---- 다시 잴 것의 대응표 ----

        static IEnumerable<(string Name, Measurements First, string[] Expected)> Cases()
        {
            var w = Fakes.HealthyWired();
            var wifi = Fakes.HealthyWifi();
            var slowSites = new List<SiteMeasure> { new SiteMeasure("a", 500), new SiteMeasure("b", 500), new SiteMeasure("c", 20), new SiteMeasure("d", 20) };

            yield return ("pc-router slow", WithGateway(w, 30), new[] { "Path" });
            yield return ("router-isp slow (latency)", w with { Path = w.Path with { IspHop = Ping(60), Anchor = Ping(65) } }, new[] { "Path" });
            yield return ("isp-site slow", w with { Sites = slowSites }, new[] { "Sites" });
            yield return ("dns slow", w with { Dns = new DnsMeasure(new DnsServerResult("current", 10, 10, 100), w.Dns.Candidates) }, new[] { "Dns" });
            yield return ("dead proxy, web fails", DeadProxy(false), new[] { "Web", "Pc", "Path", "Dns", "Web" });
            yield return ("dead proxy, web works", DeadProxy(true), new[] { "Web", "Pc", "Web" });
            yield return ("dead dns, names fail", DeadDns(false), new[] { "Names", "Pc", "Path", "Dns", "Names" });
            yield return ("dead dns, names work", DeadDns(true), new[] { "Names", "Dns", "Names" });
            yield return ("dead dns, offline", Offline(DeadDns(false)), new[] { "Pc", "Path", "Dns", "Sites" });
            yield return ("auto-tuning", w with { Pc = w.Pc with { AutoTuning = new AutoTuningInfo("restricted", false) } }, new[] { "Pc", "Download" });
            yield return ("update sharing", w with { Pc = w.Pc with { Sharing = new UpdateSharing(5, 1, false) } }, new[] { "Pc" });
            yield return ("app usage", w with { Pc = w.Pc with { UsageMbps = 10 } }, new[] { "Pc" });
            yield return ("wifi", wifi with { Pc = wifi.Pc with { Wifi = new WifiInfo(30, false, false) } }, new[] { "Pc", "Path" });
            yield return ("cable", w with { Pc = w.Pc with { Adapter = w.Pc.Adapter! with { LinkMbps = 100 } } }, new[] { "Pc" });
            yield return ("vpn + slow sites", w with { Pc = w.Pc with { VpnActive = true }, Sites = slowSites }, new[] { "Pc", "Sites" });
            yield return ("vpn + low download", WithDownload(w with { Pc = w.Pc with { VpnActive = true } }, 5), new[] { "Pc", "Download" });
            yield return ("offline", Offline(w), new[] { "Pc", "Path", "Dns", "Sites" });
        }

        public static IEnumerable<object[]> Rows() => Cases().Select((_, i) => new object[] { i });

        [Theory]
        [MemberData(nameof(Rows))]
        public async Task Recheck_measures_only_related_stages(int row)
        {
            var (name, first, expected) = Cases().ElementAt(row);
            var p = FakeProbes.From(first);
            await Run(p);
            // 첫 검사에서 다운로드가 건너뛰어졌으면(오프라인) 다시 재지 않으므로 기대값은 그대로다.
            Assert.True(expected.SequenceEqual(Tail(p)), $"{name}: got [{string.Join(",", Tail(p))}]");
        }

        [Fact]
        public async Task Download_reason_remeasures_download_and_path()
        {
            var p = FakeProbes.From(Fakes.HealthyWired(), 5, 200);
            var r = await Run(p);
            Assert.Equal(new[] { "Path", "Download" }, Tail(p));
            Assert.Equal(new double?[] { 5, 200 }, r.Downloads);
            Assert.Equal(Overall.Healthy, r.Overall);
        }

        [Fact]
        public async Task Remeasured_pc_is_used_by_later_remeasurements()
        {
            var w = Fakes.HealthyWifi();
            var first = w with { Pc = w.Pc with { Wifi = new WifiInfo(30, false, false) } };
            var second = w with { Pc = w.Pc with { Wifi = new WifiInfo(95, false, false) } };
            var p = FakeProbes.From(first);
            p.Pc = i => i == 0 ? first.Pc : second.Pc;
            await Run(p);
            Assert.Same(first.Pc, p.PcSeenByPath[0]);
            Assert.Same(second.Pc, p.PcSeenByPath[1]);
        }

        [Fact]
        public async Task Unmeasured_values_keep_first_value()
        {
            // AutoTuning → Pc와 Download만 다시 잰다. 경로·DNS·사이트는 첫 값 그대로.
            var w = Fakes.HealthyWired();
            var m = w with { Pc = w.Pc with { AutoTuning = new AutoTuningInfo("restricted", false) } };
            var r = await Run(FakeProbes.From(m, 20, 150));
            Assert.Equal(m.Path, r.Data.Path);
            Assert.Equal(m.Sites, r.Data.Sites);
            Assert.Equal(150, r.Data.DownloadMbps);
            Assert.Equal(new double?[] { 20, 150 }, r.Downloads);
        }

        [Fact]
        public async Task Offline_blip_then_fine_is_healthy()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Path = i => (i == 0 ? Offline(Fakes.HealthyWired()) : Fakes.HealthyWired()).Path;
            p.Sites = i => (i == 0 ? Offline(Fakes.HealthyWired()) : Fakes.HealthyWired()).Sites;
            var r = await Run(p);
            Assert.Equal(new[] { "Pc", "Path", "Dns", "Sites" }, Tail(p));
            Assert.Equal(0, p.Count("Download"));
            Assert.Equal(Overall.Healthy, r.Overall);
        }

        [Fact]
        public async Task Download_is_skipped_in_recheck_when_pc_went_offline()
        {
            var p = FakeProbes.From(Fakes.HealthyWired(), 5);
            p.Path = i => (i == 0 ? Fakes.HealthyWired() : Offline(Fakes.HealthyWired())).Path;
            p.Sites = i => (i == 0 ? Fakes.HealthyWired() : Offline(Fakes.HealthyWired())).Sites;
            var r = await Run(p);
            Assert.Equal(1, p.Count("Download"));
            Assert.Equal(2, p.Count("Sites")); // 예전에 잰 사이트를 지금도 된다는 증거로 쓰지 않는다
            Assert.Equal(Overall.Offline, r.Overall);
        }

        // ---- 종량제 ----

        [Fact]
        public async Task Metered_question_is_asked_once()
        {
            var p = FakeProbes.From(Metered(Fakes.HealthyWired()), 5, 5);
            int asked = 0;
            await Run(p, () => { asked++; return Yes(); });
            Assert.Equal(1, asked);
            Assert.Equal(2, p.Count("Download"));
        }

        [Fact]
        public async Task Metered_declined_means_no_download_in_recheck_and_no_second_question()
        {
            var m = Metered(WithGateway(Fakes.HealthyWired(), 30));
            var p = FakeProbes.From(m);
            int asked = 0;
            await Run(p, () => { asked++; return Task.FromResult(false); });
            Assert.Equal(1, asked);
            Assert.Equal(0, p.Count("Download"));
        }

        [Fact]
        public async Task Metered_not_asked_when_not_metered_or_offline()
        {
            int asked = 0;
            Task<bool> Ask() { asked++; return Yes(); }
            await Run(FakeProbes.From(Fakes.HealthyWired()), Ask);
            await Run(FakeProbes.From(Metered(Offline(Fakes.HealthyWired()))), Ask);
            Assert.Equal(0, asked);
        }

        [Fact]
        public async Task Metered_question_that_throws_counts_as_declined()
        {
            var p = FakeProbes.From(Metered(Fakes.HealthyWired()));
            var r = await Run(p, () => throw new InvalidOperationException("dialog"));
            Assert.Equal(0, p.Count("Download"));
            Assert.Null(r.Data.DownloadMbps);
        }

        [Fact]
        public async Task Metered_question_runs_on_the_callers_context()
        {
            var ctx = new SingleThreadContext();
            try
            {
                var p = FakeProbes.From(Metered(Fakes.HealthyWired()));
                int? askedOn = null;
                var done = new TaskCompletionSource<bool>();
                ctx.Post(async _ =>
                {
                    try
                    {
                        await new ScanRunner(p, () => T0).RunAsync(() => { askedOn = Environment.CurrentManagedThreadId; return Yes(); }, new Stages(), default);
                        done.SetResult(true);
                    }
                    catch (Exception e) { done.SetException(e); }
                }, null);
                await done.Task;
                Assert.Equal(ctx.ThreadId, askedOn);
            }
            finally { ctx.Dispose(); }
        }

        // ---- 경로 확인은 실패했지만 사이트는 되는 PC ----

        /// <summary>경로 확인 대상만 막힌 망. 측정은 정상으로 끝났고 Online만 false다.</summary>
        [Theory, InlineData(true), InlineData(false)]
        public async Task Working_sites_mean_online_whatever_the_path_check_says(bool routerReplies)
        {
            var w = Fakes.HealthyWired();
            var silent = new PingStats(50, 0, null);
            var p = FakeProbes.From(w with { Path = new PathMeasure(routerReplies ? w.Path.Gateway : silent, null, false, silent, false) });
            var r = await Run(p);
            Assert.True(r.Data.Path.Online);
            Assert.DoesNotContain(SegmentStatus.Broken, r.Segments.Values);
            Assert.Equal((Overall.Healthy, 200d), (r.Overall, r.Data.DownloadMbps!.Value));
            Assert.Equal(SegmentStatus.Normal, r.Segments[Segment.IspSite]);
        }

        // ---- 답하지 않는 서버가 정말 인터넷을 막는지 ----

        [Fact]
        public async Task Proof_is_measured_only_for_a_dead_server()
        {
            var w = Fakes.HealthyWired();
            foreach (var m in new[] { w, WithGateway(w, 60), Offline(w), w with { Dns = w.Dns with { Current = new DnsServerResult("current", 10, 10, 100) } } })
            {
                var p = FakeProbes.From(m);
                var r = await Run(p);
                Assert.Equal((0, 0), (p.Count("Names"), p.Count("Web")));
                Assert.Equal(((bool?)null, (bool?)null), (r.Data.NamesResolve, r.Data.WebWorks));
            }
        }

        [Fact]
        public async Task Proof_result_decides_between_offline_and_a_problem()
        {
            foreach (var works in new bool?[] { false, true, null })
                foreach (var m in new[] { DeadDns(works), DeadProxy(works) })
                {
                    var r = await Run(FakeProbes.From(m));
                    Assert.Equal(works == false ? Overall.Offline : Overall.Problems, r.Overall);
                    Assert.Equal((m.NamesResolve, m.WebWorks), (r.Data.NamesResolve, r.Data.WebWorks));
                }
        }

        [Fact]
        public async Task Proof_that_changes_or_throws_is_not_offline()
        {
            var p = FakeProbes.From(DeadDns(false));
            p.Names = i => i > 0;
            Assert.Equal(Overall.Problems, (await Run(p)).Overall);
            p = FakeProbes.From(DeadProxy(false));
            p.Web = _ => throw new InvalidOperationException("boom");
            Assert.Equal(Overall.Problems, (await Run(p)).Overall);
        }

        [Theory, InlineData("Names"), InlineData("Web")]
        public async Task Cancel_in_the_middle_of_the_proof_stops_promptly(string check)
        {
            var cts = new CancellationTokenSource();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var p = FakeProbes.From(check == "Names" ? DeadDns(false) : DeadProxy(false));
            p.Gate = (name, ct) =>
            {
                if (name != check) return Task.CompletedTask;
                entered.TrySetResult(true);
                return Task.Delay(Timeout.Infinite, ct);
            };
            var run = Run(p, ct: cts.Token);
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(5000)));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(run));
            Assert.Equal(check, p.Calls.Last());
        }

        /// <summary>다시 재니 서버가 멀쩡하면 첫 번의 값이 남지 않는다.</summary>
        [Fact]
        public async Task Proof_of_a_problem_that_went_away_is_dropped()
        {
            var p = FakeProbes.From(DeadDns(false));
            p.Dns = i => (i == 0 ? DeadDns(false) : Fakes.HealthyWired()).Dns;
            var stages = new Stages();
            var r = await Run(p, stages: stages);
            Assert.Equal((Overall.Healthy, (bool?)null, 1), (r.Overall, r.Data.NamesResolve, p.Count("Names")));
            Assert.Equal(1, stages.List.Count(s => s == ScanStage.Recheck));
        }

        // ---- 예외 ----

        [Fact]
        public async Task Path_exception_with_working_sites_is_not_offline()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Path = _ => throw new InvalidOperationException("boom");
            var r = await Run(p);
            Assert.NotEqual(Overall.Offline, r.Overall);
            Assert.DoesNotContain(SegmentStatus.Broken, r.Segments.Values);
            // 사이트가 연결되므로 인터넷은 되는 것이다. 다운로드도 잰다.
            Assert.Equal(1, p.Count("Download"));
            Assert.Equal(200, r.Data.DownloadMbps);
        }

        [Fact]
        public async Task Path_exception_with_dead_sites_is_offline()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Path = _ => throw new InvalidOperationException("boom");
            p.Sites = _ => new[] { new SiteMeasure("a", null), new SiteMeasure("b", null) };
            var r = await Run(p);
            Assert.Equal(Overall.Offline, r.Overall);
            Assert.Equal(0, p.Count("Download"));
        }

        [Fact]
        public async Task Pc_exception_offers_no_fixable_problem()
        {
            var w = Fakes.HealthyWired();
            // 다른 측정이 문제를 보여도(DNS가 느림) 설정을 읽지 못했으면 고치게 하지 않는다.
            var m = w with { Dns = new DnsMeasure(new DnsServerResult("current", 10, 10, 100), w.Dns.Candidates) };
            var p = FakeProbes.From(m);
            p.Pc = _ => throw new InvalidOperationException("boom");
            var r = await Run(p);
            Assert.NotEmpty(r.Problems);
            Assert.All(r.Problems, x => Assert.False(x.CanFix));
            Assert.All(r.Problems, x => Assert.False(x.CheckedByDefault));
        }

        // ---- 취소 ----

        [Fact]
        public async Task Cancel_in_the_middle_of_a_probe_stops_promptly()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Fakes.HealthyWired());
            var entered = new TaskCompletionSource<bool>();
            p.Gate = async (name, ct) =>
            {
                if (name != "Dns") return;
                entered.SetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            };
            var run = Run(p, ct: cts.Token);
            await entered.Task;
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(run));
            Assert.Equal(0, p.Count("Sites"));
        }

        [Fact]
        public async Task Cancel_while_waiting_for_the_metered_question_stops_promptly()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Metered(Fakes.HealthyWired()));
            var asked = new TaskCompletionSource<bool>();
            var never = new TaskCompletionSource<bool>();
            var run = Run(p, () => { asked.SetResult(true); return never.Task; }, ct: cts.Token);
            await asked.Task;
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(run));
            Assert.Equal(0, p.Count("Download"));
        }

        [Fact]
        public async Task Cancel_between_stages_does_not_start_the_next_probe()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Fakes.HealthyWired());
            // 측정이 취소를 무시하고 정상 반환해도 다음 단계로 가지 않는다.
            var inner = p.Path;
            p.Path = i => { cts.Cancel(); return inner(i); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(p, ct: cts.Token));
            Assert.Equal(0, p.Count("Dns"));
        }

        // ---- 취소와 다른 예외의 구분 ----

        [Fact]
        public async Task Timeout_style_cancellation_without_cancel_is_a_probe_failure()
        {
            var p = FakeProbes.From(Fakes.HealthyWired());
            p.Path = _ => throw new TaskCanceledException();
            p.Download = _ => throw new TaskCanceledException();
            var r = await Run(p); // ct는 취소되지 않았다
            Assert.Equal(1, p.Count("Download"));
            Assert.Null(r.Data.DownloadMbps);
            Assert.NotEqual(Overall.Offline, r.Overall); // 사이트는 연결됨
        }

        [Fact]
        public async Task TaskCanceled_with_cancel_propagates_as_OperationCanceled()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Fakes.HealthyWired());
            var inner = p.Path;
            p.Path = i => { cts.Cancel(); throw new TaskCanceledException(); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(p, ct: cts.Token));
            Assert.Equal(0, p.Count("Dns"));
        }

        [Fact]
        public async Task Other_exception_caused_by_cancel_in_the_last_stage_still_cancels()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Fakes.HealthyWired());
            var entered = new TaskCompletionSource<bool>();
            p.Gate = async (name, ct) =>
            {
                if (name != "Download") return;
                entered.SetResult(true);
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { throw new ObjectDisposedException("socket"); }
            };
            var run = Run(p, ct: cts.Token);
            await entered.Task;
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(run));
        }

        [Fact]
        public async Task Cancel_after_the_last_probe_with_empty_plan_still_cancels()
        {
            var cts = new CancellationTokenSource();
            var p = FakeProbes.From(Fakes.HealthyWired());
            var inner = p.Sites;
            // 마지막 측정(다운로드)이 취소를 무시하고 정상 반환해도 보고서를 내지 않는다.
            var dl = p.Download;
            p.Download = i => { cts.Cancel(); return dl(i); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(p, ct: cts.Token));
        }

        static async Task<T> WithTimeout<T>(Task<T> t)
        {
            if (await Task.WhenAny(t, Task.Delay(5000)) != t) throw new TimeoutException("did not stop promptly");
            return await t;
        }
    }
}
