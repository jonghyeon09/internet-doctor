using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Probes;
using Xunit;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>권한 창 없이 같은 프로세스 안에서 진짜 파이프로 주고받는다.</summary>
    public class ElevatedClientTests
    {
        const string Sharing = "sharing|0", Tuning = "autotuning|disabled";
        static readonly TimeSpan Long = TimeSpan.FromSeconds(30), Short = TimeSpan.FromMilliseconds(400);
        readonly FakeSettings _s = new FakeSettings();
        Func<Task<IReadOnlyList<AppUsage>>> _usage = () => throw new InvalidOperationException("unreadable");
        Task<int> _host = Task.FromResult(-1);

        /// <summary>명령줄을 윈도우처럼 나눠 진짜 권한 쪽 코드를 돌린다.</summary>
        void StartHost(string arguments)
        {
            var args = ElevatedArgumentsTests.Split(arguments);
            _host = Task.Run(() => ElevatedHost.RunAsync(args, _s, _usage, _ => Task.CompletedTask, TimeSpan.FromSeconds(5)));
        }

        /// <summary>정해진 글자를 보내고 닫는 가짜 권한 쪽.</summary>
        static Action<string> Sender(Func<Stream, Task> send) => arguments =>
        {
            string name = ElevatedArguments.PipeName(ElevatedArgumentsTests.Split(arguments)[1]);
            Task.Run(async () =>
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out))
                {
                    pipe.Connect(5000);
                    try { await send(pipe); }
                    catch (IOException) { } // 받는 쪽이 먼저 닫을 수 있다
                }
            });
        };

        static Task Write(Stream s, string text) { var b = Encoding.UTF8.GetBytes(text); return s.WriteAsync(b, 0, b.Length); }
        static string Line(string op, string status = "Applied") => "{\"op\":\"" + op + "\",\"status\":\"" + status + "\",\"restored\":false}\n";

        static Task<ElevatedReply> Run(Action<string> start, TimeSpan limit, params string[] ops) =>
            new ElevatedClient(start, limit).RunAsync(ops, true, CancellationToken.None);

        static (string, OpStatus, bool)[] Outcome(ElevatedReply reply) => reply.Results.Select(r => (r.Op, r.Status, r.Restored)).ToArray();

        static readonly (string, OpStatus, bool)[] OnlyFirstArrived = { (Sharing, OpStatus.Applied, false), (Tuning, OpStatus.Failed, false) };

        [Fact]
        public async Task Full_round_trip()
        {
            string dns = "dnsset|" + FakeSettings.Adapter + "|192.0.2.9|dhcp";
            var reply = await Run(StartHost, Long, Sharing, Tuning, dns);
            Assert.False(reply.Declined);
            Assert.Null(reply.Apps);
            Assert.Equal(new[] { (Sharing, OpStatus.Applied, false), (Tuning, OpStatus.Applied, false), (dns, OpStatus.Applied, false) }, Outcome(reply));
            Assert.Equal(0, _s.SharingMode);
            Assert.Equal(ElevatedHost.Finished, await _host);
        }

        [Fact]
        public async Task Rollback_replaces_the_earlier_result()
        {
            _s.Online = () => false;
            Assert.Equal(new[] { (Sharing, OpStatus.RolledBack, true), (Tuning, OpStatus.RolledBack, true) }, Outcome(await Run(StartHost, Long, Sharing, Tuning)));
        }

        [Fact]
        public async Task Rejected_list_is_known_to_have_changed_nothing() =>
            Assert.Equal(new[] { (Sharing, OpStatus.Failed, true), ("app-usage", OpStatus.Failed, true) }, Outcome(await Run(StartHost, Long, Sharing, "app-usage")));

        [Fact]
        public async Task App_usage_round_trip()
        {
            _usage = () => Task.FromResult<IReadOnlyList<AppUsage>>(new[] { new AppUsage("a\u0007b", 3.5) });
            var reply = await Run(StartHost, Long, "app-usage");
            Assert.Equal(new[] { new AppUsage("ab", 3.5) }, reply.Apps);
            Assert.Empty(reply.Results);
            Assert.Empty(_s.Applied);

            _usage = () => Task.FromResult<IReadOnlyList<AppUsage>>(new AppUsage[0]);
            reply = await Run(StartHost, Long, "app-usage");
            Assert.NotNull(reply.Apps);
            Assert.Empty(reply.Apps!);
        }

        [Fact]
        public async Task Failed_app_usage_gives_no_list()
        {
            var reply = await Run(StartHost, Long, "app-usage");
            Assert.Null(reply.Apps);
            Assert.Empty(reply.Results);
            Assert.Equal(ElevatedHost.Finished, await _host);
        }

        [Fact]
        public async Task Host_dying_midway_keeps_what_arrived() =>
            Assert.Equal(OnlyFirstArrived, Outcome(await Run(Sender(s => Write(s, Line(Sharing) + "{\"op\":\"" + Tuning + "\",\"sta")), Long, Sharing, Tuning)));

        [Fact]
        public async Task Silent_host_times_out_and_keeps_what_arrived()
        {
            var release = new TaskCompletionSource<bool>();
            var watch = Stopwatch.StartNew();
            var reply = await Run(Sender(async s => { await Write(s, Line(Sharing)); await release.Task; }), Short, Sharing, Tuning);
            release.SetResult(true);
            Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10));
            Assert.Equal(OnlyFirstArrived, Outcome(reply));
        }

        [Fact]
        public async Task Host_that_never_connects_times_out() =>
            Assert.Equal(new[] { (Sharing, OpStatus.Failed, false) }, Outcome(await Run(_ => { }, Short, Sharing)));

        /// <summary>권한 창을 오래 보고 있어도 제한 시간은 시작된 뒤부터 잰다.</summary>
        [Fact]
        public async Task Limit_starts_after_the_process_started()
        {
            var reply = await Run(a => { Thread.Sleep(2500); StartHost(a); }, TimeSpan.FromSeconds(2), Sharing);
            Assert.Equal(new[] { (Sharing, OpStatus.Applied, false) }, Outcome(reply));
        }

        [Fact]
        public async Task Declined_prompt_changes_nothing()
        {
            var reply = await Run(_ => throw new Win32Exception(1223), Long, Sharing);
            Assert.True(reply.Declined);
            Assert.Equal(new[] { (Sharing, OpStatus.Failed, true) }, Outcome(reply));
        }

        [Fact]
        public async Task Process_that_cannot_start_changes_nothing()
        {
            var reply = await Run(_ => throw new Win32Exception(2), Long, Sharing, Tuning);
            Assert.False(reply.Declined);
            Assert.Equal(new[] { (Sharing, OpStatus.Failed, true), (Tuning, OpStatus.Failed, true) }, Outcome(reply));
        }

        [Fact]
        public async Task Unasked_and_unreadable_lines_are_ignored()
        {
            string text = Line("autotuning|normal") + "garbage\n" + "{\"apps\":[{\"name\":\"x\",\"mbps\":1}]}\n" + Line(Sharing) + "{\"done\":true}\n" + Line(Sharing, "Failed");
            var reply = await Run(Sender(s => Write(s, text)), Long, Sharing);
            Assert.Equal(new[] { (Sharing, OpStatus.Applied, false) }, Outcome(reply));
            Assert.Null(reply.Apps);
        }

        [Fact]
        public async Task Too_long_line_ends_the_reading()
        {
            string text = Line(Sharing) + new string(' ', ElevatedClient.MaxLineBytes + 1) + "\n" + Line(Tuning);
            Assert.Equal(OnlyFirstArrived, Outcome(await Run(Sender(s => Write(s, text)), Long, Sharing, Tuning)));
        }

        [Fact]
        public async Task Too_much_output_ends_the_reading()
        {
            string filler = string.Concat(Enumerable.Repeat(new string(' ', 1023) + "\n", ElevatedClient.MaxTotalBytes / 1024));
            var reply = await Run(Sender(async s => { await Write(s, Line(Sharing)); await Write(s, filler); await Write(s, Line(Tuning)); }), Long, Sharing, Tuning);
            Assert.Equal(OnlyFirstArrived, Outcome(reply));
        }

        [Fact]
        public async Task Cancelled_before_the_prompt_starts_nothing()
        {
            bool started = false;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new ElevatedClient(_ => started = true, Long).RunAsync(new[] { Sharing }, true, new CancellationToken(true)));
            Assert.False(started);
        }

        [Fact]
        public async Task Cancelled_midway_returns_what_arrived()
        {
            var release = new TaskCompletionSource<bool>();
            using (var cts = new CancellationTokenSource())
            {
                var start = Sender(async s => { await Write(s, Line(Sharing)); await Task.Delay(300); cts.Cancel(); await release.Task; });
                var run = new ElevatedClient(start, Long).RunAsync(new[] { Sharing, Tuning }, true, cts.Token);
                Assert.Same(run, await Task.WhenAny(run, Task.Delay(10_000)));
                release.SetResult(true);
                Assert.Equal(OnlyFirstArrived, Outcome(await run));
            }
        }

        [Fact]
        public async Task No_ops_show_no_prompt()
        {
            bool started = false;
            Assert.Empty((await Run(_ => started = true, Long)).Results);
            Assert.False(started);
        }

        [Fact]
        public void Only_this_user_and_administrators_may_use_the_pipe()
        {
            var expected = new HashSet<string> { WindowsIdentity.GetCurrent().User!.Value, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value };
            using (var pipe = ElevatedClient.CreatePipe(Guid.NewGuid().ToString("N")))
            {
                var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
                Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
                Assert.True(expected.SetEquals(rules.Select(r => r.IdentityReference.Value)), "unexpected accounts"); // 계정 번호는 찍지 않는다
            }
        }

        [Fact]
        public void Process_is_this_program_with_a_permission_prompt()
        {
            var info = ElevatedClient.StartInfo("--elevated x");
            Assert.Equal(("runas", true, "--elevated x"), (info.Verb, info.UseShellExecute, info.Arguments));
            Assert.Equal("InternetDoctor.exe", Path.GetFileName(info.FileName));
            Assert.True(Path.IsPathRooted(info.FileName));
        }
    }
}
