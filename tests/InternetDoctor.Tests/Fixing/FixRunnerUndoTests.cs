using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using Xunit;
using static InternetDoctor.Tests.Fixing.FixRig;

namespace InternetDoctor.Tests.Fixing
{
    public sealed class FixRunnerUndoTests : IDisposable
    {
        const ProblemId Dns = ProblemId.Dns, Proxy = ProblemId.Proxy, Tuning = ProblemId.AutoTuning, Sharing = ProblemId.UpdateSharing;
        readonly FixRig _rig = new FixRig();
        public void Dispose() => _rig.Dispose();

        static string[] Show(FixRun run) => run.Results.Select(r => $"{r.Id} {r.Outcome}").ToArray();

        [Fact]
        public async Task Fix_then_undo_after_a_restart_brings_everything_back()
        {
            await _rig.Fix(Dns, Proxy, Tuning, Sharing);
            var run = await _rig.Undo();
            Assert.Equal(new[] { "Dns ChangedUnmeasured", "Proxy ChangedUnmeasured", "AutoTuning ChangedUnmeasured", "UpdateSharing ChangedUnmeasured" }, Show(run));
            Assert.All(run.Results, r => Assert.True(r.Before == null && r.After == null));
            Assert.Empty(run.Skipped);
            Assert.False(run.StillOffline);
            Assert.False(_rig.Settings.Dns[Id].V4Manual);
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Equal("disabled", _rig.Settings.AutoTuning);
            Assert.Equal(3, _rig.Settings.SharingMode);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Undo_uses_one_prompt_then_the_proxy_and_measures_nothing()
        {
            var entries = _rig.AllFixed();
            UndoEntry[]? during = null;
            _rig.Elevated.Before = () => during = _rig.Saved.ToArray();
            await _rig.Undo();
            var call = Assert.Single(_rig.Elevated.Calls);
            Assert.Equal(new[] { ToDhcp, "autotuning|disabled", "sharing|3" }, call.Ops);
            Assert.True(call.WasOnline);
            Assert.Equal("proxy|1", _rig.Applied.Last());
            Assert.Equal(entries.Select(e => e with { Confirmed = false }), during);
            Assert.Empty(_rig.Probes.Calls);
            Assert.Equal(0, _rig.WebCalls); // 원래 죽어 있던 프록시로 되돌리는 것이므로 웹이 되는지는 보지 않는다
        }

        [Fact]
        public async Task Undo_skips_ChangedElsewhere_and_missing_adapter_and_keeps_the_entries()
        {
            var entries = _rig.AllFixed();
            _rig.Settings.AutoTuning = "restricted";
            _rig.Settings.Dns.Clear();
            var run = await _rig.Undo();
            Assert.Equal(new[] { (Dns, UndoCheck.AdapterMissing), (Tuning, UndoCheck.ChangedElsewhere) }, run.Skipped);
            Assert.Equal(new[] { "Proxy ChangedUnmeasured", "UpdateSharing ChangedUnmeasured" }, Show(run));
            Assert.Equal("restricted", _rig.Settings.AutoTuning);
            Assert.Equal(new[] { entries[0], entries[2] }, _rig.Saved);
        }

        [Fact]
        public async Task Nothing_ready_does_nothing()
        {
            _rig.Store.Save(new[] { Entry(Tuning, "autotuning|disabled", "autotuning|normal") });
            var run = await _rig.Undo();
            Assert.Equal(new[] { (Tuning, UndoCheck.ChangedElsewhere) }, run.Skipped);
            Assert.Empty(run.Results);
            Assert.Empty(_rig.Elevated.Calls);
            Assert.Equal(0, _rig.Settings.OnlineChecks);
        }

        [Fact]
        public async Task Undo_without_admin_ops_shows_no_prompt()
        {
            _rig.AllFixed();
            _rig.Store.Save(new[] { Entry(Proxy, "proxy|1", "proxy|0") });
            Assert.Equal(new[] { "Proxy ChangedUnmeasured" }, Show(await _rig.Undo()));
            Assert.Empty(_rig.Elevated.Calls);
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Declined_undo_changes_nothing_and_leaves_the_file()
        {
            var entries = _rig.AllFixed();
            _rig.Elevated.Decline = true;
            var run = await _rig.Undo();
            Assert.True(run.Declined);
            Assert.Empty(run.Results);
            Assert.Empty(_rig.Settings.Applied);
            Assert.Equal(entries, _rig.Saved);
        }

        [Fact]
        public async Task Cut_off_undo_keeps_the_entries_unconfirmed_and_the_proxy_untouched()
        {
            var entries = _rig.AllFixed();
            _rig.Elevated.Reply = r => r with { Finished = false };
            var run = await _rig.Undo();
            Assert.Equal(4, run.Results.Count);
            Assert.All(run.Results, r => Assert.Equal(Outcome.Failed, r.Outcome));
            Assert.False(_rig.Settings.ProxyEnabled);
            Assert.Equal(entries.Select(e => e with { Confirmed = e.Id == Proxy }), _rig.Saved);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task Failed_undo_returns_to_the_previous_entry_only_if_put_back(bool confirmed, bool restored)
        {
            _rig.AllFixed();
            var entries = new[] { Entry(Proxy, "proxy|1", "proxy|0", confirmed), Entry(Tuning, "autotuning|disabled", "autotuning|normal", confirmed) };
            _rig.Store.Save(entries);
            _rig.Settings.BeforeApply = op => throw new SettingChangeException(restored, new Exception("x"));
            Assert.Equal(new[] { "Proxy Failed", "AutoTuning Failed" }, Show(await _rig.Undo()));
            Assert.Equal(entries.Select(e => e with { Confirmed = confirmed && restored }), _rig.Saved);
        }

        [Fact]
        public async Task Undo_that_cuts_the_connection_is_rolled_back_and_the_entry_stays()
        {
            var entries = _rig.AllFixed().Take(1).ToArray();
            _rig.Store.Save(entries);
            _rig.Settings.Online = () => _rig.Settings.Dns[Id].V4Manual;
            var run = await _rig.Undo();
            Assert.Equal(new[] { "Dns RolledBack" }, Show(run));
            Assert.False(run.StillOffline);
            Assert.Equal(entries, _rig.Saved);
        }

        [Fact]
        public async Task Crash_during_undo_can_be_undone_again()
        {
            _rig.AllFixed();
            _rig.Elevated.Before = () =>
            {
                _rig.Settings.Dns[Id] = new DnsConfig(new[] { "1.1.1.1" }, new string[0], true, false, false); // 절반만 된 채 멈췄다
                throw new InvalidOperationException("crash");
            };
            await _rig.Undo();
            _rig.Elevated.Before = null;
            Assert.Equal(4, (await _rig.Undo()).Results.Count);
            Assert.False(_rig.Settings.Dns[Id].V4Manual);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Unreadable_or_unsavable_file_stops_the_undo()
        {
            var entries = _rig.AllFixed();
            using (new FileStream(_rig.UndoFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.True((await _rig.Undo()).UndoSaveFailed);
            _rig.BlockSaving();
            Assert.True((await _rig.Undo()).UndoSaveFailed);
            Assert.Empty(_rig.Settings.Applied);
            Assert.Empty(_rig.Elevated.Calls);
            Assert.Equal(entries, _rig.Saved);
        }

        [Fact]
        public async Task At_most_eight_entries_are_undone_at_once()
        {
            var entries = Enumerable.Range(10, 10).Select(i =>
            {
                string id = "{00000000-0000-0000-0000-0000000000" + i + "}";
                _rig.Settings.Dns[id] = new DnsConfig(new[] { "1.1.1.1", "1.0.0.1" }, new string[0], true, false, false);
                return Entry(Dns, "dnsset|" + id + "|dhcp|dhcp", "dnsset|" + id + "|1.1.1.1,1.0.0.1|dhcp");
            }).ToArray();
            _rig.Store.Save(entries);
            var run = await _rig.Undo();
            Assert.Equal(8, run.Results.Count);
            Assert.All(run.Results, r => Assert.Equal(Outcome.ChangedUnmeasured, r.Outcome));
            Assert.Equal(entries.Skip(8), _rig.Saved);
            await _rig.Undo();
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Proxy_does_not_use_up_one_of_the_eight_slots()
        {
            var dns = Enumerable.Range(10, 9).Select(i =>
            {
                string id = "{00000000-0000-0000-0000-0000000000" + i + "}";
                _rig.Settings.Dns[id] = new DnsConfig(new[] { "1.1.1.1", "1.0.0.1" }, new string[0], true, false, false);
                return Entry(Dns, "dnsset|" + id + "|dhcp|dhcp", "dnsset|" + id + "|1.1.1.1,1.0.0.1|dhcp");
            }).ToArray();
            _rig.Settings.ProxyEnabled = false;
            _rig.Store.Save(new[] { Entry(Proxy, "proxy|1", "proxy|0") }.Concat(dns).ToList());
            await _rig.Undo();
            Assert.Equal(8, Assert.Single(_rig.Elevated.Calls).Ops.Length);
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Equal(dns.Skip(8), _rig.Saved);
        }

        [Fact]
        public async Task Proxy_comes_after_eight_others_too()
        {
            var dns = Enumerable.Range(10, 8).Select(i =>
            {
                string id = "{00000000-0000-0000-0000-0000000000" + i + "}";
                _rig.Settings.Dns[id] = new DnsConfig(new[] { "1.1.1.1", "1.0.0.1" }, new string[0], true, false, false);
                return Entry(Dns, "dnsset|" + id + "|dhcp|dhcp", "dnsset|" + id + "|1.1.1.1,1.0.0.1|dhcp");
            });
            _rig.Settings.ProxyEnabled = false;
            _rig.Store.Save(dns.Concat(new[] { Entry(Proxy, "proxy|1", "proxy|0") }).ToList());
            Assert.Equal(9, (await _rig.Undo()).Results.Count);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Successful_undo_on_an_offline_pc_leaves_nothing_to_ask_about()
        {
            _rig.AllFixed();
            _rig.Settings.Online = () => false;
            Assert.False((await _rig.Undo()).StillOffline);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Unsure_undo_on_an_offline_pc_is_reported()
        {
            _rig.AllFixed();
            _rig.Settings.Online = () => false;
            _rig.Elevated.Reply = r => r with { Finished = false };
            Assert.True((await _rig.Undo()).StillOffline);
        }

        [Fact]
        public async Task Proxy_is_not_turned_on_with_an_address_set_after_the_fix()
        {
            await _rig.Fix(Proxy);
            var saved = _rig.Saved;
            _rig.Settings.ProxyServer = "127.0.0.1:8080";
            var run = await _rig.Undo();
            Assert.Equal(new[] { (Proxy, UndoCheck.ChangedElsewhere) }, run.Skipped);
            Assert.False(_rig.Settings.ProxyEnabled);
            Assert.Equal(saved, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_address_set_during_the_prompt_stops_its_undo()
        {
            await _rig.Fix(Proxy, Sharing);
            var saved = _rig.Saved;
            _rig.Elevated.After = () => _rig.Settings.ProxyServer = "127.0.0.1:8080";
            Assert.Equal(new[] { "Proxy Failed", "UpdateSharing ChangedUnmeasured" }, Show(await _rig.Undo()));
            Assert.False(_rig.Settings.ProxyEnabled);
            Assert.Equal(saved.Take(1), _rig.Saved);
        }

        [Fact]
        public async Task Cancel_before_the_undo_starts_throws_and_leaves_the_file()
        {
            var entries = _rig.AllFixed();
            using (var cts = new CancellationTokenSource())
            {
                _rig.Elevated.Before = cts.Cancel;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rig.Undo(cts.Token));
            }
            Assert.Empty(_rig.Settings.Applied);
            Assert.Equal(entries, _rig.Saved);
        }

        [Fact]
        public async Task Cancel_after_the_elevated_undo_finishes_the_file()
        {
            var entries = _rig.AllFixed();
            using (var cts = new CancellationTokenSource())
            {
                _rig.Elevated.After = cts.Cancel;
                var run = await _rig.Undo(cts.Token);
                Assert.Equal(new[] { "Dns ChangedUnmeasured", "Proxy Failed", "AutoTuning ChangedUnmeasured", "UpdateSharing ChangedUnmeasured" }, Show(run));
            }
            Assert.Equal(new[] { entries[1] }, _rig.Saved);
        }
    }
}
