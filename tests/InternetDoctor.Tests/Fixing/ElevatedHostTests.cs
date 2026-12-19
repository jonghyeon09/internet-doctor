using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    public class ElevatedHostTests
    {
        const string Sharing = "sharing|0", Tuning = "autotuning|disabled";
        const string Dns = "dnsset|" + FakeSettings.Adapter + "|192.0.2.9|dhcp";
        readonly FakeSettings _s = new FakeSettings();
        readonly List<TimeSpan> _waits = new List<TimeSpan>();
        readonly List<OpResult> _reports = new List<OpResult>();

        Task Wait(TimeSpan t) { _waits.Add(t); return Task.CompletedTask; }

        Task<IReadOnlyList<OpResult>> Execute(bool wasOnline, params string[] ops) =>
            ElevatedHost.ExecuteAsync(ops, wasOnline, _s, r => { _reports.Add(r); return true; }, Wait);

        static OpResult Applied(string op) => new OpResult(op, OpStatus.Applied, false, null);

        async Task AssertRejected(params string[] ops)
        {
            var results = await Execute(true, ops);
            Assert.Equal(ops, results.Select(r => r.Op));
            Assert.All(results, r => Assert.Equal((OpStatus.Failed, true), (r.Status, r.Restored)));
            Assert.Equal(results, _reports);
            Assert.Empty(_s.Applied);
            Assert.Equal(0, _s.OnlineChecks);
        }

        [Fact] public Task Invalid_op_runs_nothing() => AssertRejected(Sharing, "autotuning|fast", Tuning);
        [Fact] public Task Proxy_op_is_rejected_in_elevated_process() => AssertRejected(Sharing, "proxy|0");
        [Fact] public Task Candidate_dns_is_rejected() => AssertRejected(Sharing, "dns|" + FakeSettings.Adapter + "|google");
        [Fact] public Task App_usage_is_not_a_setting() => AssertRejected(Sharing, "app-usage");
        [Fact] public Task Repeated_op_is_rejected() => AssertRejected(Sharing, Sharing);

        [Fact]
        public async Task More_than_eight_ops_are_rejected()
        {
            var ops = Enumerable.Range(1, 9).Select(i => "dnsset|" + FakeSettings.Adapter + "|192.0.2." + i + "|dhcp").ToArray();
            await AssertRejected(ops);
            var eight = await Execute(true, ops.Take(8).ToArray());
            Assert.Equal(8, eight.Count(r => r.Status == OpStatus.Applied));
        }

        [Fact]
        public async Task Applies_in_order_and_stops_checking_once_online()
        {
            var results = await Execute(true, Sharing, Tuning);
            Assert.Equal(new[] { Applied(Sharing), Applied(Tuning) }, results);
            Assert.Equal(results, _reports);
            Assert.Equal((0, "disabled"), (_s.SharingMode!.Value, _s.AutoTuning));
            Assert.Equal(1, _s.OnlineChecks);
            Assert.Empty(_waits);
        }

        [Fact]
        public async Task One_failure_does_not_stop_others()
        {
            _s.BeforeApply = op => { if (op is SetUpdateSharing) throw new SettingChangeException(true, new InvalidOperationException("why")); };
            var results = await Execute(true, Sharing, Tuning);
            Assert.Equal(new[] { new OpResult(Sharing, OpStatus.Failed, true, "why"), Applied(Tuning) }, results);
        }

        /// <summary>약속에 없는 예외는 어디까지 바뀌었는지 알 수 없으므로 돌아갔다고 하지 않는다.</summary>
        [Fact]
        public async Task Failure_says_whether_the_setting_was_put_back()
        {
            _s.BeforeApply = op => throw (op is SetUpdateSharing
                ? new SettingChangeException(false, new InvalidOperationException("half"))
                : new InvalidOperationException("unexpected"));
            var results = await Execute(true, Sharing, Tuning);
            Assert.Equal(new[] { (OpStatus.Failed, false), (OpStatus.Failed, false) }, results.Select(r => (r.Status, r.Restored)));
        }

        [Fact]
        public async Task Op_whose_current_value_is_unreadable_is_not_applied()
        {
            _s.SharingMode = null;
            var results = await Execute(true, Sharing, Tuning);
            Assert.Equal((OpStatus.Failed, true), (results[0].Status, results[0].Restored));
            Assert.Equal(Applied(Tuning), results[1]);
            Assert.Equal(new FixOp[] { new SetAutoTuning("disabled") }, _s.Applied);
        }

        [Fact]
        public async Task No_online_check_when_nothing_changed()
        {
            _s.Unreadable = true;
            Assert.Single(await Execute(true, Sharing));
            Assert.Equal(0, _s.OnlineChecks);
        }

        [Fact]
        public async Task Rolls_back_in_reverse_when_connection_lost()
        {
            _s.Online = () => false;
            var results = await Execute(true, Dns, Sharing, Tuning);
            Assert.Equal(new[] { Dns, Sharing, Tuning }.Select(op => new OpResult(op, OpStatus.RolledBack, true, null)), results);
            Assert.Equal(new[] { Dns, Sharing, Tuning, "autotuning|normal", "sharing|1", "dnsset|" + FakeSettings.Adapter + "|dhcp|dhcp" },
                _s.Applied.Select(o => o.Encode()));
            Assert.Equal(3, _s.OnlineChecks);
            Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3) }, _waits);
            Assert.Equal(new[] { Dns, Sharing, Tuning, Tuning, Sharing, Dns }, _reports.Select(r => r.Op));
        }

        [Fact]
        public async Task Late_connection_is_not_rolled_back()
        {
            _s.Online = () => _s.OnlineChecks == 3;
            Assert.Equal(new[] { Applied(Sharing) }, await Execute(true, Sharing));
            Assert.Equal(0, _s.SharingMode);
        }

        [Fact]
        public async Task Failed_check_counts_as_offline()
        {
            _s.Online = () => throw new InvalidOperationException();
            Assert.Equal(new[] { OpStatus.RolledBack }, (await Execute(true, Sharing)).Select(r => r.Status));
            Assert.Equal(3, _s.OnlineChecks);
        }

        [Fact]
        public async Task No_rollback_when_it_was_offline_before()
        {
            _s.Online = () => false;
            Assert.Equal(new[] { Applied(Sharing) }, await Execute(false, Sharing));
            Assert.Equal(0, _s.SharingMode);
            Assert.Equal(0, _s.OnlineChecks);
        }

        /// <summary>되돌리기는 이 길로 온다. 원래의 DNS 서버가 죽어 있어도 부탁받은 값 그대로 둔다.</summary>
        [Fact]
        public async Task Undo_to_a_dead_server_is_kept_when_no_rollback_was_asked()
        {
            string adapter = FakeSettings.Adapter, toDhcp = "dnsset|" + adapter + "|dhcp|dhcp";
            _s.Dns[adapter] = new DnsConfig(new[] { "1.1.1.1" }, new string[0], true, false, false);
            _s.DeadServers.Add("192.0.2.1");
            Assert.Equal(new[] { Applied(toDhcp), Applied(Tuning) }, await Execute(false, toDhcp, Tuning));
            Assert.Equal((false, "disabled"), (_s.Dns[adapter].V4Manual, _s.AutoTuning));
            Assert.False(await _s.IsOnlineAsync());
        }

        /// <summary>되돌리기가 실패했을 때 예외의 Restored는 "바뀐 값 그대로"라는 뜻이므로 처음 값으로 돌아갔다고 보면 안 된다.</summary>
        [Fact]
        public async Task Failed_rollback_is_not_reported_as_restored_and_others_continue()
        {
            _s.Online = () => false;
            _s.BeforeApply = op => { if (op.Encode() == "autotuning|normal") throw new SettingChangeException(true, new InvalidOperationException()); };
            var results = await Execute(true, Sharing, Tuning);
            Assert.Equal(new[] { (OpStatus.RolledBack, true), (OpStatus.RolledBack, false) }, results.Select(r => (r.Status, r.Restored)));
            Assert.Equal(1, _s.SharingMode);
        }

        /// <summary>일부만 바뀐 채 실패한 작업이 연결을 끊었을 수 있다.</summary>
        [Fact]
        public async Task Half_done_failure_is_put_back_when_connection_lost()
        {
            _s.Online = () => false;
            _s.BeforeApply = op =>
            {
                if (op.Encode() != Sharing) return;
                _s.SharingMode = 2;
                throw new SettingChangeException(false, new InvalidOperationException("half"));
            };
            Assert.Equal(new[] { new OpResult(Sharing, OpStatus.Failed, true, "half") }, await Execute(true, Sharing));
            Assert.Equal(1, _s.SharingMode);
        }

        // ---- 실행 전체 ----

        static Task<IReadOnlyList<AppUsage>> NoUsage() => throw new InvalidOperationException("not asked");

        [Fact]
        public async Task Malformed_arguments_do_nothing()
        {
            int code = await ElevatedHost.RunAsync(new[] { "--elevated", "x", "1", Sharing }, _s, NoUsage, Wait, TimeSpan.Zero);
            Assert.Equal(ElevatedHost.BadArguments, code);
            Assert.Empty(_s.Applied);
        }

        [Fact]
        public void Program_returns_the_exit_code_without_a_window() =>
            Assert.Equal(ElevatedHost.BadArguments, Program.Main(new[] { "--elevated", "x" }));

        [Fact]
        public async Task Nothing_is_changed_when_nobody_listens()
        {
            var args = new[] { "--elevated", Guid.NewGuid().ToString("N"), "1", Sharing };
            Assert.Equal(ElevatedHost.NotConnected, await ElevatedHost.RunAsync(args, _s, NoUsage, Wait, TimeSpan.FromMilliseconds(200)));
            Assert.Empty(_s.Applied);
        }

        /// <summary>앱이 닫혀도 하던 작업은 끝내고 인터넷을 확인해 되돌린다. 다음 작업은 시작하지 않는다.</summary>
        [Fact]
        public async Task Closed_app_stops_new_ops_but_not_the_rollback()
        {
            string id = Guid.NewGuid().ToString("N");
            using (var server = new NamedPipeServerStream(ElevatedArguments.PipeName(id), PipeDirection.In, 1))
            {
                _s.Online = () => false;
                _s.BeforeApply = _ => server.Dispose();
                await ElevatedHost.RunAsync(new[] { "--elevated", id, "1", Sharing, Tuning }, _s, NoUsage, Wait, TimeSpan.FromSeconds(5));
            }
            Assert.Equal(new[] { "sharing|0", "sharing|1" }, _s.Applied.Select(o => o.Encode()));
            Assert.Equal(3, _s.OnlineChecks);
        }
    }
}
