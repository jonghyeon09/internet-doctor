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

        /// <summary>시험용 프로세스. 파이프에 연결하는 것은 이 시험 프로세스다.</summary>
        sealed class FakeProcess : IElevatedProcess
        {
            public FakeProcess(Task exited, int? id = null) { Exited = exited; Id = id; }
            public int? Id { get; }
            public Task Exited { get; }
            public bool IsDisposed;
            public void Dispose() => IsDisposed = true;
        }

        static readonly int ThisProcess = Process.GetCurrentProcess().Id;
        static readonly Task Never = new TaskCompletionSource<bool>().Task;
        static readonly FakeProcess Alive = new FakeProcess(Never), Ended = new FakeProcess(Task.CompletedTask);

        /// <summary>명령줄을 윈도우처럼 나눠 진짜 권한 쪽 코드를 돌린다.</summary>
        IElevatedProcess StartHost(string arguments)
        {
            var args = ElevatedArgumentsTests.Split(arguments);
            _host = Task.Run(() => ElevatedHost.RunAsync(args, _s, _usage, _ => Task.CompletedTask, TimeSpan.FromSeconds(5)));
            return new FakeProcess(_host, ThisProcess);
        }

        /// <summary>정해진 글자를 보내고 닫는 가짜 권한 쪽.</summary>
        static Func<string, IElevatedProcess?> Sender(Func<Stream, Task> send, bool isObservable = false, int? id = null) => arguments =>
        {
            string name = ElevatedArguments.PipeName(ElevatedArgumentsTests.Split(arguments)[1]);
            var sending = Task.Run(async () =>
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out))
                {
                    pipe.Connect(5000);
                    try { await send(pipe); }
                    catch (IOException) { } // 받는 쪽이 먼저 닫을 수 있다
                }
            });
            return isObservable ? new FakeProcess(sending, id) : null; // null이면 프로세스를 알 수 없는 경우다
        };

        static Task Write(Stream s, string text) { var b = Encoding.UTF8.GetBytes(text); return s.WriteAsync(b, 0, b.Length); }
        static string Line(string op, string status = "Applied") => "{\"op\":\"" + op + "\",\"status\":\"" + status + "\",\"restored\":false}\n";

        static Task<ElevatedReply> Run(Func<string, IElevatedProcess?> start, TimeSpan limit, params string[] ops) =>
            new ElevatedClient(start, limit).RunAsync(ops, true, CancellationToken.None);

        static (string, OpStatus, bool)[] Outcome(ElevatedReply reply) => reply.Results.Select(r => (r.Op, r.Status, r.Restored)).ToArray();

        static readonly (string, OpStatus, bool)[] OnlyFirstArrived = { (Sharing, OpStatus.Applied, false), (Tuning, OpStatus.Failed, false) };

        /// <summary>느린 PC에서 여러 설정을 바꾸고 확인하고 되돌리는 동안 먼저 포기하면, 결과를 몰라 실패로 보인다.</summary>
        [Fact]
        public void Reply_limit_leaves_room_for_a_slow_pc() => Assert.Equal(TimeSpan.FromMinutes(4), ElevatedClient.DefaultReplyLimit);

        [Fact]
        public async Task Full_round_trip()
        {
            string dns = "dnsset|" + FakeSettings.Adapter + "|192.0.2.9|dhcp";
            var reply = await Run(StartHost, Long, Sharing, Tuning, dns);
            Assert.Equal((false, true, null), (reply.Declined, reply.Finished, reply.Error));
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

        /// <summary>잘린 답. 받은 것은 남고, 받지 못한 작업에는 까닭이 적힌다.</summary>
        static void AssertCutOff(ElevatedReply reply, string error, params (string, OpStatus, bool)[] expected)
        {
            Assert.Equal(expected, Outcome(reply));
            Assert.Equal((false, false, error), (reply.Declined, reply.Finished, reply.Error));
            Assert.All(reply.Results.Where(r => r.Status == OpStatus.Failed), r => Assert.Equal(error, r.Error));
        }

        [Fact]
        public async Task Host_dying_midway_keeps_what_arrived() =>
            AssertCutOff(await Run(Sender(s => Write(s, Line(Sharing) + "{\"op\":\"" + Tuning + "\",\"sta")), Long, Sharing, Tuning), "connection closed early", OnlyFirstArrived);

        [Fact]
        public async Task Silent_host_times_out_and_keeps_what_arrived()
        {
            var release = new TaskCompletionSource<bool>();
            var watch = Stopwatch.StartNew();
            var reply = await Run(Sender(async s => { await Write(s, Line(Sharing)); await release.Task; }), Short, Sharing, Tuning);
            release.SetResult(true);
            Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10));
            AssertCutOff(reply, "timed out", OnlyFirstArrived);
        }

        /// <summary>끝난 것을 알 수 없는 프로세스도 제한 시간까지 기다린다.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Living_process_that_never_connects_times_out(bool isKnown)
        {
            var watch = Stopwatch.StartNew();
            var reply = await Run(_ => isKnown ? Alive : null, Short, Sharing);
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(300));
            AssertCutOff(reply, "timed out", (Sharing, OpStatus.Failed, false));
        }

        [Fact]
        public async Task Process_that_ends_without_connecting_is_noticed_soon()
        {
            var watch = Stopwatch.StartNew();
            AssertCutOff(await Run(_ => Ended, Long, Sharing), "helper ended early", (Sharing, OpStatus.Failed, false));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        }

        /// <summary>받는 쪽이 들여다보기 전에 다 쓰고 끝난 경우. 시작 함수가 돌아올 때는 이미 끝나 있다.</summary>
        [Fact]
        public async Task Process_that_ends_right_after_writing_loses_nothing()
        {
            var send = Sender(s => Write(s, Line(Sharing) + Line(Tuning) + "{\"done\":true}\n"), true, ThisProcess);
            var reply = await Run(a => { var p = send(a)!; p.Exited.Wait(); return p; }, Long, Sharing, Tuning);
            Assert.Equal(new[] { (Sharing, OpStatus.Applied, false), (Tuning, OpStatus.Applied, false) }, Outcome(reply));
            Assert.True(reply.Finished);
        }

        [Fact]
        public async Task Process_that_ends_without_the_last_line_keeps_the_partial_results()
        {
            var send = Sender(s => Write(s, Line(Sharing)), true, ThisProcess);
            AssertCutOff(await Run(a => { var p = send(a)!; p.Exited.Wait(); return p; }, Long, Sharing, Tuning), "connection closed early", OnlyFirstArrived);
        }

        [Fact]
        public async Task Process_is_held_until_the_reply_is_complete()
        {
            FakeProcess? process = null;
            bool wasHeld = false;
            var send = Sender(async s => { await Task.Delay(100); wasHeld = !process!.IsDisposed; await Write(s, "{\"done\":true}\n"); });
            await Run(a => { process = new FakeProcess(Never); send(a); return process; }, Long, Sharing);
            Assert.True(wasHeld);
            Assert.True(process!.IsDisposed);
        }

        [Fact]
        public async Task Another_process_on_the_pipe_is_not_believed()
        {
            var send = Sender(s => Write(s, Line(Sharing) + "{\"done\":true}\n"), true, ThisProcess + 1);
            AssertCutOff(await Run(send, Long, Sharing), "unexpected sender", (Sharing, OpStatus.Failed, false));
        }

        /// <summary>윈도우에 부탁해 시작한 진짜 프로세스로, 권한 창 없이 끝과 번호를 알아보는지 본다.</summary>
        [Fact]
        public async Task Real_process_tells_its_id_and_exit()
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "where.exe"), "/?") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
            var started = Process.Start(info)!;
            int id = started.Id;
            using (var process = new ElevatedProcess(started))
            {
                Assert.Equal(id, process.Id);
                Assert.Same(process.Exited, await Task.WhenAny(process.Exited, Task.Delay(10_000)));
            }
        }

        /// <summary>권한 창을 오래 보고 있어도 제한 시간은 시작된 뒤부터 잰다.</summary>
        [Fact]
        public async Task Limit_starts_after_the_process_started()
        {
            var reply = await Run(a => { Thread.Sleep(2500); return StartHost(a); }, TimeSpan.FromSeconds(2), Sharing);
            Assert.Equal(new[] { (Sharing, OpStatus.Applied, false) }, Outcome(reply));
        }

        [Fact]
        public async Task Declined_prompt_changes_nothing()
        {
            var reply = await Run(_ => throw new Win32Exception(1223), Long, Sharing);
            Assert.Equal((true, true), (reply.Declined, reply.Finished)); // 바뀐 것이 없다는 것이 확실하다
            Assert.Equal(new[] { (Sharing, OpStatus.Failed, true) }, Outcome(reply));
        }

        [Fact]
        public async Task Process_that_cannot_start_changes_nothing()
        {
            var reply = await Run(_ => throw new Win32Exception(2), Long, Sharing, Tuning);
            Assert.Equal((false, true), (reply.Declined, reply.Finished));
            Assert.NotNull(reply.Error);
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
            AssertCutOff(await Run(Sender(s => Write(s, text)), Long, Sharing, Tuning), "too much output", OnlyFirstArrived);
        }

        [Fact]
        public async Task Too_much_output_ends_the_reading()
        {
            string filler = string.Concat(Enumerable.Repeat(new string(' ', 1023) + "\n", ElevatedClient.MaxTotalBytes / 1024));
            var reply = await Run(Sender(async s => { await Write(s, Line(Sharing)); await Write(s, filler); await Write(s, Line(Tuning)); }), Long, Sharing, Tuning);
            AssertCutOff(reply, "too much output", OnlyFirstArrived);
        }

        [Fact]
        public async Task Cancelled_before_the_prompt_starts_nothing()
        {
            bool started = false;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new ElevatedClient(_ => { started = true; return null; }, Long).RunAsync(new[] { Sharing }, true, new CancellationToken(true)));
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
                AssertCutOff(await run, "cancelled", OnlyFirstArrived);
            }
        }

        /// <summary>취소한 뒤에 권한을 승인해도, 새로 뜬 쪽은 파이프를 찾지 못해 아무것도 하지 않는다.</summary>
        [Fact]
        public async Task Cancelled_during_the_prompt_leaves_no_pipe()
        {
            using (var cts = new CancellationTokenSource())
            {
                int code = -1;
                IElevatedProcess? Start(string arguments)
                {
                    cts.Cancel();
                    code = ElevatedHost.RunAsync(ElevatedArgumentsTests.Split(arguments), _s, _usage, _ => Task.CompletedTask, TimeSpan.FromMilliseconds(300)).Result;
                    return Alive;
                }
                var reply = await new ElevatedClient(Start, Long).RunAsync(new[] { Sharing }, true, cts.Token);
                Assert.Equal(ElevatedHost.NotConnected, code);
                AssertCutOff(reply, "cancelled", (Sharing, OpStatus.Failed, false));
                Assert.Empty(_s.Applied);
            }
        }

        [Fact]
        public async Task Declining_after_a_cancel_is_still_a_decline()
        {
            using (var cts = new CancellationTokenSource())
            {
                var reply = await new ElevatedClient(_ => { cts.Cancel(); throw new Win32Exception(1223); }, Long).RunAsync(new[] { Sharing }, true, cts.Token);
                Assert.Equal((true, true), (reply.Declined, reply.Finished));
            }
        }

        [Fact]
        public async Task No_ops_show_no_prompt()
        {
            bool started = false;
            Assert.Empty((await Run(_ => { started = true; return null; }, Long)).Results);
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
            var info = ElevatedClient.StartInfo("--elevated x", IntPtr.Zero);
            Assert.Equal(("runas", true, "--elevated x"), (info.Verb, info.UseShellExecute, info.Arguments));
            Assert.Equal("InternetDoctor.exe", Path.GetFileName(info.FileName));
            Assert.True(Path.IsPathRooted(info.FileName));
        }

        /// <summary>.NET은 ErrorDialog가 켜져 있을 때만 창 핸들을 윈도우에 넘긴다.</summary>
        [Fact]
        public void Permission_prompt_belongs_to_our_window()
        {
            var info = ElevatedClient.StartInfo("--elevated x", new IntPtr(0x1234));
            Assert.Equal((true, new IntPtr(0x1234)), (info.ErrorDialog, info.ErrorDialogParentHandle));
        }
    }
}
