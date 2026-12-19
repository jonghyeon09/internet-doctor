using System;
using System.Collections.Generic;
using System.Globalization;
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
    public sealed class FixRunnerFixTests : IDisposable
    {
        const ProblemId Dns = ProblemId.Dns, Proxy = ProblemId.Proxy, Tuning = ProblemId.AutoTuning, Sharing = ProblemId.UpdateSharing;
        readonly FixRig _rig = new FixRig();
        public void Dispose() => _rig.Dispose();

        static readonly UndoEntry DnsFixed = Fixed(Dns, ToDhcp, ToCloudflare), ProxyFixed = Fixed(Proxy, "proxy|1", "proxy|0") with { ProxyServer = "127.0.0.1:9" },
            TuningFixed = Fixed(Tuning, "autotuning|disabled", "autotuning|normal"), SharingFixed = Fixed(Sharing, "sharing|3", "sharing|0");

        static string[] Show(FixRun run) => run.Results.Select(r => $"{r.Id} {r.Outcome} {r.Before ?? "-"} {r.After ?? "-"}").ToArray();

        static Exception ApplyFailed(bool restored) => new SettingChangeException(restored, new Exception("x"));

        void AssertUntouched()
        {
            Assert.Empty(_rig.Settings.Applied);
            Assert.Empty(_rig.Elevated.Calls);
        }

        Report WithDns(DnsConfig dns) => _rig.Report with
        {
            Data = _rig.Report.Data with { Pc = _rig.Report.Data.Pc with { Adapter = _rig.Report.Data.Pc.Adapter! with { Dns = dns } } },
        };

        // ---- 고르기

        [Fact]
        public async Task All_four_are_fixed_with_one_prompt_then_the_proxy()
        {
            var run = await _rig.Fix(Sharing, Tuning, Proxy, Dns);
            Assert.Equal(new[] { "Dns Improved 84 ms 12 ms", "Proxy Improved - -", "AutoTuning Improved 100 Mbps 212 Mbps", "UpdateSharing ChangedUnmeasured - -" }, Show(run));
            Assert.False(run.Declined || run.UndoSaveFailed || run.StillOffline);
            Assert.Empty(run.Skipped);
            var call = Assert.Single(_rig.Elevated.Calls);
            Assert.Equal(new[] { ToCloudflare, "autotuning|normal", "sharing|0" }, call.Ops);
            Assert.True(call.WasOnline);
            Assert.Equal(new[] { ToCloudflare, "autotuning|normal", "sharing|0", "proxy|0" }, _rig.Applied);
            Assert.Equal(new[] { DnsFixed, ProxyFixed, TuningFixed, SharingFixed }, _rig.Saved);
            Assert.Equal(new[] { "Pc", "Dns", "Download", "Download" }, _rig.Probes.Calls);
            Assert.Equal(1, _rig.Probes.MaxActive);
        }

        [Fact]
        public async Task Only_chosen_problems_are_applied()
        {
            await _rig.Fix(Sharing);
            Assert.Equal(new[] { "sharing|0" }, _rig.Applied);
            Assert.Equal(new[] { SharingFixed }, _rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
            Assert.Equal(0, _rig.WebCalls);
        }

        [Fact]
        public async Task Guide_only_or_missing_problem_is_never_applied_even_if_chosen()
        {
            _rig.Report = _rig.Report with { Problems = new[] { new Problem(Dns, false, false, "cloudflare"), new Problem(ProblemId.Cable, true, true, null) } };
            var run = await _rig.Fix(Dns, ProblemId.Cable, Tuning);
            Assert.Empty(run.Results);
            AssertUntouched();
            Assert.False(Directory.Exists(_rig.Folder));
        }

        [Fact]
        public async Task Nothing_chosen_does_nothing_even_when_the_file_is_locked()
        {
            _rig.Store.Save(new[] { TuningFixed });
            using (new FileStream(_rig.UndoFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var run = await _rig.Fix();
                Assert.Empty(run.Results);
                Assert.False(run.UndoSaveFailed || run.Declined || run.StillOffline);
            }
            AssertUntouched();
            Assert.Equal(0, _rig.Settings.OnlineChecks);
        }

        // ---- 준비

        [Fact]
        public async Task Ipv6_dns_is_changed_only_where_it_can_be()
        {
            var v6 = new DnsConfig(new[] { "192.0.2.1" }, new[] { "2001:db8::1" }, false, false, false);
            _rig.Settings.Dns[Id] = v6;
            _rig.Report = WithDns(v6);
            await _rig.Fix(Dns);
            Assert.Equal(new[] { "dnsset|" + Id + "|1.1.1.1,1.0.0.1|2606:4700:4700::1111,2606:4700:4700::1001" }, Assert.Single(_rig.Elevated.Calls).Ops);

            _rig.Settings.Dns[Id] = v6;
            _rig.Settings.Ipv6Enabled = false;
            await _rig.Fix(Dns);
            Assert.Equal(new[] { ToCloudflare }, _rig.Elevated.Calls[1].Ops);
        }

        [Fact]
        public async Task Link_local_dns_is_the_same_with_and_without_its_zone()
        {
            _rig.Settings.Dns[Id] = new DnsConfig(new[] { "192.0.2.1" }, new[] { "fe80::1" }, false, true, false);
            _rig.Settings.Ipv6Enabled = false;
            _rig.Report = WithDns(new DnsConfig(new[] { "192.0.2.1" }, new[] { "fe80::1%12" }, false, true, false));
            Assert.Equal(Outcome.Improved, Assert.Single((await _rig.Fix(Dns)).Results).Outcome);
        }

        [Theory]
        [InlineData("dns made manual")]
        [InlineData("dns from another network")]
        [InlineData("same dns made manual")]
        [InlineData("dns encrypted")]
        [InlineData("dns per profile")]
        [InlineData("adapter gone")]
        [InlineData("proxy off")]
        [InlineData("proxy address")]
        [InlineData("tuning other")]
        [InlineData("tuning normal")]
        [InlineData("sharing other")]
        [InlineData("sharing unreadable")]
        [InlineData("sharing not restorable")]
        public async Task Changed_or_unrestorable_value_fails_alone(string change)
        {
            var s = _rig.Settings;
            var id = change.StartsWith("proxy") ? Proxy : change.StartsWith("tuning") ? Tuning : change.StartsWith("sharing") ? Sharing : Dns;
            switch (change)
            {
                case "dns made manual": s.Dns[Id] = new DnsConfig(new[] { "192.0.2.9" }, new string[0], true, false, false); break;
                case "dns from another network": s.Dns[Id] = new DnsConfig(new[] { "192.0.2.9" }, new string[0], false, false, false); break;
                case "same dns made manual": s.Dns[Id] = FakeSettings.Automatic with { V4Manual = true }; break;
                case "dns encrypted": s.Dns[Id] = FakeSettings.Automatic with { Encrypted = true }; break;
                case "dns per profile":
                    s.Dns[Id] = FakeSettings.Automatic with { V4Manual = true, PerProfile = true };
                    _rig.Report = WithDns(s.Dns[Id]); // 검사 때도 같았다
                    break;
                case "adapter gone": s.Dns.Clear(); break;
                case "proxy off": s.ProxyEnabled = false; break;
                case "proxy address": s.ProxyServer = "127.0.0.1:8080"; break;
                case "tuning other": s.AutoTuning = "restricted"; break;
                case "tuning normal": s.AutoTuning = "normal"; break;
                case "sharing other": s.SharingMode = 1; break;
                case "sharing unreadable": s.SharingMode = null; break;
                case "sharing not restorable":
                    s.SharingMode = 99;
                    _rig.Report = _rig.Report with { Data = _rig.Report.Data with { Pc = _rig.Report.Data.Pc with { Sharing = new UpdateSharing(3, 99, false) } } };
                    break;
            }
            var other = id == Sharing ? Tuning : Sharing;
            var run = await _rig.Fix(id, other);
            Assert.Equal(Outcome.Failed, run.Results.Single(r => r.Id == id).Outcome);
            Assert.NotEqual(Outcome.Failed, run.Results.Single(r => r.Id == other).Outcome);
            Assert.Equal(new[] { other == Tuning ? "autotuning|normal" : "sharing|0" }, _rig.Applied);
            Assert.Equal(other, Assert.Single(_rig.Saved).Id);
        }

        [Fact]
        public async Task Unreadable_settings_change_nothing()
        {
            _rig.Settings.Unreadable = true;
            var run = await _rig.Fix(Dns, Proxy, Tuning, Sharing);
            Assert.All(run.Results, r => Assert.Equal(Outcome.Failed, r.Outcome));
            Assert.Equal(4, run.Results.Count);
            AssertUntouched();
            Assert.False(Directory.Exists(_rig.Folder));
        }

        // ---- 되돌리기 파일

        [Fact]
        public async Task Undo_is_saved_unconfirmed_before_the_first_change()
        {
            IReadOnlyList<UndoEntry>? atPrompt = null, atProxy = null;
            _rig.Elevated.Before = () => atPrompt = _rig.Saved;
            _rig.Settings.BeforeApply = op => { if (op is SetProxyEnabled) atProxy = _rig.Saved; };
            await _rig.Fix(Dns, Proxy);
            Assert.Equal(new[] { DnsFixed with { Confirmed = false }, ProxyFixed with { Confirmed = false } }, atPrompt);
            Assert.Equal(ProxyFixed with { Confirmed = false }, atProxy!.Single(e => e.Id == Proxy));
        }

        [Fact]
        public async Task Save_failure_changes_nothing()
        {
            _rig.Store.Save(new[] { SharingFixed });
            _rig.BlockSaving();
            var run = await _rig.Fix(Dns, Proxy);
            Assert.True(run.UndoSaveFailed);
            Assert.Empty(run.Results);
            AssertUntouched();
            Assert.Equal(new[] { SharingFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Unreadable_file_changes_nothing()
        {
            _rig.Store.Save(new[] { SharingFixed });
            using (new FileStream(_rig.UndoFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.True((await _rig.Fix(Dns, Proxy)).UndoSaveFailed);
            AssertUntouched();
        }

        [Fact]
        public async Task Failed_save_after_the_changes_leaves_entries_unconfirmed()
        {
            _rig.Elevated.After = _rig.BlockSaving;
            var run = await _rig.Fix(Dns);
            Assert.False(run.UndoSaveFailed);
            Assert.Equal(Outcome.Improved, Assert.Single(run.Results).Outcome);
            Assert.Equal(new[] { DnsFixed with { Confirmed = false } }, _rig.Saved);
        }

        [Fact]
        public async Task Failed_op_is_removed_from_undo_and_the_others_continue()
        {
            _rig.Settings.BeforeApply = op => { if (op is SetAutoTuning) throw ApplyFailed(true); };
            var run = await _rig.Fix(Dns, Proxy, Tuning, Sharing);
            Assert.Equal("AutoTuning Failed - -", Show(run)[2]);
            Assert.Equal(new[] { DnsFixed, ProxyFixed, SharingFixed }, _rig.Saved);
            Assert.DoesNotContain("Download", _rig.Probes.Calls);
        }

        [Fact]
        public async Task Failed_op_that_was_not_put_back_stays_unconfirmed()
        {
            _rig.Settings.BeforeApply = op => throw ApplyFailed(false);
            Assert.Equal(new[] { "AutoTuning Failed - -" }, Show(await _rig.Fix(Tuning)));
            Assert.Equal(new[] { TuningFixed with { Confirmed = false } }, _rig.Saved);
        }

        static readonly UndoEntry OlderDns = Entry(Dns, "dnsset|" + Id + "|192.0.2.50|dhcp", ToGoogle);

        void OnGoogleAfter(params UndoEntry[] older)
        {
            var google = new DnsConfig(new[] { "8.8.8.8", "8.8.4.4" }, new string[0], true, false, false);
            _rig.Settings.Dns[Id] = google;
            _rig.Report = WithDns(google);
            _rig.Store.Save(older);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Failed_fix_brings_back_the_older_entry_it_was_merged_into(bool confirmed)
        {
            var older = OlderDns with { Confirmed = confirmed };
            OnGoogleAfter(SharingFixed, older);
            IReadOnlyList<UndoEntry>? during = null;
            _rig.Elevated.Before = () => during = _rig.Saved;
            _rig.Settings.BeforeApply = op => throw ApplyFailed(true);
            await _rig.Fix(Dns);
            Assert.Equal(new[] { SharingFixed, Fixed(Dns, OlderDns.RestoreOp, ToCloudflare, false) }, during);
            Assert.Equal(new[] { SharingFixed, older }, _rig.Saved);
        }

        [Fact]
        public async Task Second_fix_keeps_the_first_original()
        {
            OnGoogleAfter(SharingFixed, OlderDns);
            await _rig.Fix(Dns);
            Assert.Equal(new[] { SharingFixed, Fixed(Dns, OlderDns.RestoreOp, ToCloudflare) }, _rig.Saved);
        }

        static readonly UndoEntry NothingToUndo = Entry(Tuning, "autotuning|disabled", "autotuning|normal", false);

        [Fact]
        public async Task Unconfirmed_entry_with_nothing_to_undo_is_dropped_before_merging()
        {
            var confirmed = Entry(Dns, ToDhcp, ToGoogle); // 확인된 항목은 원래 값이어도 둔다
            _rig.Store.Save(new[] { NothingToUndo, confirmed });
            _rig.Settings.BeforeApply = op => throw ApplyFailed(true);
            await _rig.Fix(Tuning, Sharing);
            Assert.Equal(new[] { confirmed }, _rig.Saved);
        }

        // ---- 거절, 끊김

        [Fact]
        public async Task Declined_prompt_changes_nothing_and_leaves_no_undo()
        {
            _rig.Elevated.Decline = true;
            var run = await _rig.Fix(Dns, Proxy, Tuning);
            Assert.True(run.Declined);
            Assert.False(run.UndoSaveFailed);
            Assert.Empty(run.Results);
            Assert.Empty(_rig.Settings.Applied);
            Assert.Equal(0, _rig.WebCalls);
            Assert.Empty(_rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Declined_prompt_leaves_the_older_entries_as_they_were()
        {
            OnGoogleAfter(NothingToUndo, OlderDns);
            _rig.Elevated.Decline = true;
            await _rig.Fix(Dns, Tuning);
            Assert.Equal(new[] { NothingToUndo, OlderDns }, _rig.Saved);
        }

        [Fact]
        public async Task Cut_off_reply_confirms_nothing_and_the_proxy_is_not_touched()
        {
            _rig.Elevated.Reply = r => r with { Finished = false, Error = "timed out" };
            var run = await _rig.Fix(Dns, Proxy);
            Assert.Equal(new[] { "Dns Failed - -", "Proxy Failed - -" }, Show(run));
            Assert.False(run.Declined);
            Assert.Equal(new[] { ToCloudflare }, _rig.Applied);
            Assert.Equal(0, _rig.WebCalls);
            Assert.Equal(new[] { DnsFixed with { Confirmed = false } }, _rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Finished_reply_with_only_failures_lets_the_proxy_go_on()
        {
            _rig.Settings.BeforeApply = op => { if (op is RestoreDns) throw ApplyFailed(true); };
            Assert.Equal(new[] { "Dns Failed - -", "Proxy Improved - -" }, Show(await _rig.Fix(Dns, Proxy)));
            Assert.Equal(new[] { ProxyFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Crash_during_the_change_can_be_undone_after_a_restart()
        {
            // 바꾸는 중에 프로그램이 죽은 것처럼, 그 순간의 파일만 가지고 새로 시작한다
            string copy = Path.Combine(_rig.Folder, "restart");
            _rig.Elevated.After = () =>
            {
                Directory.CreateDirectory(copy);
                File.Copy(_rig.UndoFile, Path.Combine(copy, "undo.json"));
                throw new InvalidOperationException("crash");
            };
            var run = await _rig.Fix(Dns, Tuning);
            Assert.Equal(new[] { "Dns Failed - -", "AutoTuning Failed - -" }, Show(run));
            Assert.Equal(new[] { DnsFixed with { Confirmed = false }, TuningFixed with { Confirmed = false } }, _rig.Saved);
            Assert.Equal("normal", _rig.Settings.AutoTuning);

            _rig.Elevated.After = null;
            var undo = await _rig.Runner(copy).UndoAsync(CancellationToken.None);
            Assert.Equal(new[] { "Dns ChangedUnmeasured - -", "AutoTuning ChangedUnmeasured - -" }, Show(undo));
            Assert.Equal("disabled", _rig.Settings.AutoTuning);
            Assert.False(_rig.Settings.Dns[Id].V4Manual);
            Assert.Empty(new UndoStore(copy).Load().Entries);
        }

        // ---- 프록시

        [Fact]
        public async Task Proxy_alone_shows_no_prompt()
        {
            Assert.Equal(new[] { "Proxy Improved - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Empty(_rig.Elevated.Calls);
            Assert.Equal(new[] { ProxyFixed }, _rig.Saved);
            Assert.Equal(2, _rig.WebCalls);
        }

        [Fact]
        public async Task Proxy_is_put_back_when_the_web_stops_working()
        {
            _rig.Web = _ => Task.FromResult(_rig.Settings.ProxyEnabled);
            Assert.Equal(new[] { "Proxy RolledBack - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(new[] { "proxy|0", "proxy|1" }, _rig.Applied);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Proxy_that_cannot_be_put_back_stays_unconfirmed()
        {
            _rig.Web = _ => Task.FromResult(_rig.Settings.ProxyEnabled);
            // 여기서 Restored는 바뀐 값으로 남았다는 뜻이다
            _rig.Settings.BeforeApply = op => { if (op is SetProxyEnabled p && p.Enabled) throw ApplyFailed(true); };
            Assert.Equal(new[] { "Proxy Failed - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(new[] { ProxyFixed with { Confirmed = false } }, _rig.Saved);
        }

        [Theory]
        [InlineData("fails", "works", "Improved")]
        [InlineData("works", "works", "NoChange")]
        [InlineData("unknown", "works", "ChangedUnmeasured")]
        [InlineData("works", "fails", "RolledBack")]
        [InlineData("fails", "fails", "NoChange")]
        [InlineData("unknown", "fails", "NoChange")]
        [InlineData("fails", "unknown", "ChangedUnmeasured")]
        [InlineData("works", "unknown", "RolledBack")]
        [InlineData("unknown", "unknown", "ChangedUnmeasured")]
        public async Task Proxy_outcome_compares_the_web_before_and_after(string before, string after, string expected)
        {
            _rig.Web = _ =>
            {
                string now = _rig.Settings.ProxyEnabled ? before : after;
                return now == "unknown" ? throw new InvalidOperationException() : Task.FromResult(now == "works");
            };
            Assert.Equal(new[] { $"Proxy {expected} - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(expected == "RolledBack", _rig.Settings.ProxyEnabled);
            Assert.Equal(expected == "RolledBack" ? new UndoEntry[0] : new[] { ProxyFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_is_not_put_back_onto_an_address_the_user_just_set()
        {
            _rig.Web = _ =>
            {
                if (_rig.Settings.ProxyEnabled) return Task.FromResult(true);
                _rig.Settings.ProxyServer = "127.0.0.1:8080";
                return Task.FromResult(false);
            };
            Assert.Equal(new[] { "Proxy Failed - -" }, Show(await _rig.Fix(Proxy)));
            Assert.False(_rig.Settings.ProxyEnabled);
            Assert.Equal(new[] { ProxyFixed with { Confirmed = false } }, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_address_that_cannot_be_stored_fails_alone()
        {
            string address = "127.0.0.1:9\u0001";
            _rig.Settings.ProxyServer = address;
            _rig.Report = _rig.Report with { Data = _rig.Report.Data with { Pc = _rig.Report.Data.Pc with { Proxy = new ProxyInfo(true, address, false, false) } } };
            Assert.Equal(new[] { "Proxy Failed - -", "UpdateSharing ChangedUnmeasured - -" }, Show(await _rig.Fix(Proxy, Sharing)));
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Equal(new[] { SharingFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_without_effect_is_no_change_and_stays_fixed()
        {
            _rig.Web = _ => Task.FromResult(false);
            Assert.Equal(new[] { "Proxy NoChange - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(new[] { ProxyFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_whose_effect_cannot_be_checked_is_unmeasured()
        {
            _rig.Web = _ => _rig.Settings.ProxyEnabled ? Task.FromResult(false) : throw new InvalidOperationException();
            Assert.Equal(new[] { "Proxy ChangedUnmeasured - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(new[] { ProxyFixed }, _rig.Saved);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Proxy_that_fails_to_change(bool restored)
        {
            _rig.Settings.BeforeApply = op => throw ApplyFailed(restored);
            Assert.Equal(new[] { "Proxy Failed - -" }, Show(await _rig.Fix(Proxy)));
            Assert.Equal(restored ? new UndoEntry[0] : new[] { ProxyFixed with { Confirmed = false } }, _rig.Saved);
        }

        [Fact]
        public async Task Proxy_changed_by_the_user_during_the_prompt_is_left_alone()
        {
            _rig.Elevated.Before = () => _rig.Settings.ProxyServer = "127.0.0.1:8080";
            Assert.Equal(new[] { "Proxy Failed - -", "UpdateSharing ChangedUnmeasured - -" }, Show(await _rig.Fix(Proxy, Sharing)));
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Equal(new[] { SharingFixed }, _rig.Saved);
        }

        // ---- 연결 확인

        [Fact]
        public async Task Lost_connection_is_rolled_back_and_reported()
        {
            _rig.Settings.Online = () => _rig.Settings.Applied.Count == 0;
            var run = await _rig.Fix(Dns);
            Assert.Equal(new[] { "Dns RolledBack - -" }, Show(run));
            Assert.True(run.StillOffline);
            Assert.Empty(_rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Connection_that_comes_back_after_the_rollback_is_not_reported()
        {
            _rig.Settings.Online = () => !_rig.Settings.Dns[Id].V4Manual;
            var run = await _rig.Fix(Dns);
            Assert.Equal(Outcome.RolledBack, Assert.Single(run.Results).Outcome);
            Assert.False(run.StillOffline);
        }

        [Fact]
        public async Task Rollback_that_failed_is_reported_as_failed_and_can_be_undone()
        {
            _rig.Settings.Online = () => _rig.Settings.Applied.Count == 0;
            _rig.Settings.BeforeApply = op => { if (op is SetAutoTuning a && a.Level == "disabled") throw ApplyFailed(true); };
            Assert.Equal(new[] { "AutoTuning Failed - -" }, Show(await _rig.Fix(Tuning)));
            Assert.Equal(new[] { TuningFixed with { Confirmed = false } }, _rig.Saved);
        }

        [Fact]
        public async Task Pc_that_was_offline_keeps_the_change_and_is_still_offline()
        {
            _rig.Settings.Online = () => false;
            var run = await _rig.Fix(Sharing);
            Assert.False(Assert.Single(_rig.Elevated.Calls).WasOnline);
            Assert.True(run.StillOffline);
            Assert.Equal(new[] { SharingFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Offline_pc_without_any_change_left_has_nothing_to_ask_about()
        {
            _rig.Settings.Online = () => false;
            _rig.Settings.BeforeApply = op => throw ApplyFailed(true);
            Assert.False((await _rig.Fix(Sharing)).StillOffline);
        }

        [Fact]
        public async Task Failed_online_check_counts_as_offline()
        {
            _rig.Settings.Online = () => throw new InvalidOperationException();
            await _rig.Fix(Sharing);
            Assert.False(Assert.Single(_rig.Elevated.Calls).WasOnline);
        }

        // ---- 다시 재기

        [Fact]
        public async Task Failed_probe_is_unmeasured_not_failed()
        {
            _rig.Probes.Dns = _ => throw new InvalidOperationException();
            _rig.Probes.Download = _ => throw new InvalidOperationException();
            Assert.Equal(new[] { "Dns ChangedUnmeasured 84 ms -", "AutoTuning ChangedUnmeasured 100 Mbps -" }, Show(await _rig.Fix(Dns, Tuning)));
            Assert.Equal(new[] { DnsFixed, TuningFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Dns_of_another_adapter_or_the_old_server_is_not_compared()
        {
            var pc = _rig.Report.Data.Pc;
            _rig.Probes.Pc = _ => pc; // 아직 예전 서버로 보인다
            Assert.Equal(new[] { "Dns ChangedUnmeasured 84 ms -" }, Show(await _rig.Fix(Dns)));

            _rig.Settings.Dns[Id] = FakeSettings.Automatic;
            _rig.Probes.Pc = _ => pc with { Adapter = pc.Adapter! with { Id = FakeSettings.OtherAdapter, Dns = _rig.Settings.Dns[Id] } };
            Assert.Equal(new[] { "Dns ChangedUnmeasured 84 ms -" }, Show(await _rig.Fix(Dns)));
            Assert.DoesNotContain("Dns", _rig.Probes.Calls);
        }

        [Fact]
        public async Task Dead_dns_has_no_number_before()
        {
            _rig.Report = _rig.Report with { Data = _rig.Report.Data with { Dns = _rig.Report.Data.Dns with { Current = new DnsServerResult("current", 10, 0, null) } } };
            _rig.Probes.Dns = _ => _rig.Report.Data.Dns with { Current = new DnsServerResult("current", 10, 10, 8.44) };
            Assert.Equal(new[] { "Dns Improved - 8.4 ms" }, Show(await _rig.Fix(Dns)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("100")]
        [InlineData("100 -")]
        [InlineData("- 100")]
        public async Task Download_is_not_repeated_without_two_values_to_compare(string downloads)
        {
            _rig.Report = _rig.Report with
            {
                Downloads = downloads.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(d => d == "-" ? (double?)null : 100).ToList(),
            };
            Assert.Equal(new[] { "AutoTuning ChangedUnmeasured - -" }, Show(await _rig.Fix(Tuning)));
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Numbers_do_not_follow_the_culture()
        {
            var old = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // 이어지는 작업에도 전해진다
            try
            {
                _rig.Report = _rig.Report with { Downloads = new double?[] { 3.5, 3.5 } };
                Assert.Equal(new[] { "AutoTuning Improved 3.5 Mbps 212 Mbps" }, Show(await _rig.Fix(Tuning)));
            }
            finally { CultureInfo.CurrentCulture = old; }
        }

        // ---- 취소

        [Fact]
        public async Task Cancel_before_the_changes_throws_and_leaves_the_file()
        {
            _rig.Store.Save(new[] { OlderDns });
            var bytes = File.ReadAllBytes(_rig.UndoFile);
            using (var cts = new CancellationTokenSource())
            {
                _rig.Settings.Online = () => { cts.Cancel(); return true; };
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rig.Fix(cts.Token, Sharing, Proxy));
            }
            AssertUntouched();
            Assert.Equal(bytes, File.ReadAllBytes(_rig.UndoFile));
        }

        [Fact]
        public async Task Cancel_thrown_by_the_prompt_means_nothing_started()
        {
            _rig.Store.Save(new[] { OlderDns });
            using (var cts = new CancellationTokenSource())
            {
                _rig.Elevated.Before = cts.Cancel;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rig.Fix(cts.Token, Sharing, Proxy));
            }
            Assert.Empty(_rig.Settings.Applied);
            Assert.Equal(new[] { OlderDns }, _rig.Saved);
        }

        [Fact]
        public async Task Cancel_while_the_prompt_is_open_is_a_cut_off_run()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Elevated.CancelAtPrompt = cts;
                var run = await _rig.Fix(cts.Token, Dns, Proxy);
                Assert.Equal(new[] { "Dns Failed - -", "Proxy Failed - -" }, Show(run));
                Assert.False(run.Declined || run.UndoSaveFailed);
            }
            Assert.Empty(_rig.Settings.Applied);
            Assert.Equal(0, _rig.WebCalls);
            Assert.Equal(new[] { DnsFixed with { Confirmed = false } }, _rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Cancel_during_the_first_web_check_throws_and_leaves_the_file()
        {
            _rig.Store.Save(new[] { OlderDns });
            using (var cts = new CancellationTokenSource())
            {
                _rig.Web = async ct => { cts.CancelAfter(20); await Task.Delay(Timeout.Infinite, ct); return true; };
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rig.Fix(cts.Token, Proxy));
            }
            AssertUntouched();
            Assert.Equal(new[] { OlderDns }, _rig.Saved);
        }

        [Fact]
        public async Task Cancel_after_the_elevated_changes_finishes_the_file_and_starts_nothing_new()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Elevated.After = cts.Cancel;
                var run = await _rig.Fix(cts.Token, Dns, Proxy, Tuning);
                Assert.Equal(new[] { "Dns ChangedUnmeasured 84 ms -", "Proxy Failed - -", "AutoTuning ChangedUnmeasured 100 Mbps -" }, Show(run));
            }
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Equal(new[] { DnsFixed, TuningFixed }, _rig.Saved);
            Assert.Empty(_rig.Probes.Calls);
        }

        [Fact]
        public async Task Cancel_after_a_rollback_still_reports_it()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Settings.Online = () => !_rig.Settings.Dns[Id].V4Manual;
                _rig.Elevated.After = cts.Cancel;
                Assert.Equal(new[] { "Dns RolledBack - -", "Proxy Failed - -" }, Show(await _rig.Fix(cts.Token, Dns, Proxy)));
            }
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Cancel_while_the_proxy_effect_is_checked_keeps_the_confirmed_change()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Web = async ct =>
                {
                    if (_rig.Settings.ProxyEnabled) return false;
                    cts.CancelAfter(20);
                    await Task.Delay(Timeout.Infinite, ct);
                    return true;
                };
                Assert.Equal(new[] { "Proxy ChangedUnmeasured - -" }, Show(await _rig.Fix(cts.Token, Proxy)));
            }
            Assert.Equal(new[] { ProxyFixed }, _rig.Saved);
        }

        [Fact]
        public async Task Cancel_does_not_stop_the_check_that_protects_a_working_web()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Web = async ct =>
                {
                    if (_rig.Settings.ProxyEnabled) return true;
                    cts.Cancel();
                    await Task.Delay(20, ct);
                    return false;
                };
                Assert.Equal(new[] { "Proxy RolledBack - -" }, Show(await _rig.Fix(cts.Token, Proxy)));
            }
            Assert.True(_rig.Settings.ProxyEnabled);
            Assert.Empty(_rig.Saved);
        }

        [Fact]
        public async Task Cancel_while_measuring_returns_the_run()
        {
            using (var cts = new CancellationTokenSource())
            {
                _rig.Probes.Gate = async (name, ct) => { cts.CancelAfter(20); await Task.Delay(Timeout.Infinite, ct); };
                var run = await _rig.Fix(cts.Token, Dns, Tuning);
                Assert.Equal(new[] { "Dns ChangedUnmeasured 84 ms -", "AutoTuning ChangedUnmeasured 100 Mbps -" }, Show(run));
            }
            Assert.Equal(new[] { "Pc" }, _rig.Probes.Calls);
            Assert.Equal(new[] { DnsFixed, TuningFixed }, _rig.Saved);
        }
    
        sealed class Seen : IProgress<ProblemId>
        {
            readonly Action<ProblemId> _report;
            public Seen(Action<ProblemId> report) { _report = report; }
            public void Report(ProblemId value) => _report(value);
        }

        [Fact]
        public async Task Remeasuring_is_reported_after_every_change_and_only_for_measured_items()
        {
            using (var rig = new FixRig())
            {
                var seen = new List<(ProblemId, int?, bool)>();
                await rig.Runner().FixAsync(rig.Report, new[] { ProblemId.Dns, ProblemId.Proxy, ProblemId.AutoTuning, ProblemId.UpdateSharing }, CancellationToken.None,
                    new Seen(id => seen.Add((id, rig.Settings.SharingMode, rig.Settings.ProxyEnabled))));
                Assert.Equal(new[] { (ProblemId.Dns, (int?)0, false), (ProblemId.AutoTuning, (int?)0, false) }, seen);

                seen.Clear();
                await rig.Runner().FixAsync(rig.Report, new[] { ProblemId.UpdateSharing }, CancellationToken.None, new Seen(id => seen.Add((id, null, false))));
                Assert.Empty(seen);
            }
        }

        /// <summary>검사 때와 같은 기준: 절반 이상 답하지 않으면 죽은 서버다.</summary>
        [Theory, InlineData(0, true), InlineData(5, true), InlineData(6, false), InlineData(10, false)]
        public async Task New_server_is_dead_by_the_same_rule_as_the_scan(int answered, bool isDead)
        {
            using (var rig = new FixRig())
            {
                rig.Probes.Dns = _ => rig.Report.Data.Dns with { Current = new DnsServerResult("current", 10, answered, answered == 0 ? (double?)null : 80) };
                var result = (await rig.Fix(ProblemId.Dns)).Results.Single();
                Assert.Equal((Outcome.NoChange, isDead), (result.Outcome, result.AfterIsDead));
                Assert.Equal(rig.Saved.Single().RestoreOp, result.Target?.RestoreOp);
                Assert.Equal(FixRig.ToDhcp, (await rig.Undo()).Results.Single().Target?.RestoreOp);
            }
        }

        [Theory, InlineData(true), InlineData(false)]
        public async Task Result_says_whether_the_pc_was_online_before(bool wasOnline)
        {
            using (var rig = new FixRig())
            {
                rig.Settings.Online = () => wasOnline;
                var run = await rig.Fix(ProblemId.UpdateSharing);
                Assert.Equal((wasOnline, !wasOnline), (run.WasOnline, run.StillOffline));
                Assert.Equal(wasOnline, (await rig.Undo()).WasOnline);
            }
        }
    }
}
