using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>일반 권한 쪽. 권한 창을 띄우고 파이프로 결과를 받는다.</summary>
    internal sealed class ElevatedClient : IElevated
    {
        internal const int MaxLineBytes = 4 * 1024, MaxTotalBytes = 64 * 1024;
        const int DeclinedByUser = 1223; // ERROR_CANCELLED
        static readonly TimeSpan DefaultReplyLimit = TimeSpan.FromSeconds(120);
        readonly Action<string> _start;
        readonly TimeSpan _replyLimit;

        public ElevatedClient() : this(StartElevated, DefaultReplyLimit) { }

        /// <summary>start는 인수를 받아 권한 쪽을 시작하고 돌아온다. 시험에서는 같은 프로세스 안에서 돌린다.</summary>
        internal ElevatedClient(Action<string> start, TimeSpan replyLimit) { _start = start; _replyLimit = replyLimit; }

        public async Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var reply = new Reply(ops);
            if (ops.Count == 0) return reply.Build();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    string id = Guid.NewGuid().ToString("N");
                    string arguments = new ElevatedArguments(id, wasOnline, ops).ToCommandLine();
                    pipe = CreatePipe(id);
                    // 먼저 기다리기 시작해야 빨리 끝난 권한 쪽의 결과를 놓치지 않는다
                    var connected = pipe.WaitForConnectionAsync(stop.Token);
                    ProbeTasks.Observe(connected);
                    await Task.Run(() => _start(arguments)).ConfigureAwait(false); // 권한 창에 답할 때까지 돌아오지 않는다
                    stop.CancelAfter(_replyLimit);
                    await ReceiveAsync(pipe, connected, reply, stop.Token).ConfigureAwait(false);
                    return reply.Build();
                }
                catch (Win32Exception e) when (e.NativeErrorCode == DeclinedByUser) { return reply.NothingRan(true, "declined"); }
                catch (Exception e) { return reply.NothingRan(false, e.Message); }
                finally { pipe?.Dispose(); }
            }
        }

        /// <summary>끝 줄, 끊김, 시간 초과, 취소, 너무 많은 출력 중 먼저 온 것에서 멈춘다. 그때까지 받은 것은 남는다. 예외는 나가지 않는다.</summary>
        static async Task ReceiveAsync(PipeStream pipe, Task connected, Reply reply, CancellationToken ct)
        {
            try
            {
                await connected.ConfigureAwait(false);
                // .NET Framework는 이미 시작한 읽기를 취소하지 못하므로 파이프를 닫아 끝낸다
                using (ct.Register(pipe.Dispose)) await ReadLinesAsync(pipe, reply).ConfigureAwait(false);
            }
            catch (Exception) { }
        }

        static async Task ReadLinesAsync(PipeStream pipe, Reply reply)
        {
            var buffer = new byte[MaxLineBytes];
            var line = new MemoryStream();
            int total = 0, count;
            while ((count = await pipe.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if ((total += count) > MaxTotalBytes) return;
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] != '\n')
                    {
                        if (line.Length == MaxLineBytes) return;
                        line.WriteByte(buffer[i]);
                        continue;
                    }
                    var message = ElevatedMessage.TryParse(line.ToArray());
                    line.SetLength(0);
                    if (message == null) continue;
                    if (message.IsEnd) return;
                    reply.Accept(message);
                }
            }
        }

        /// <summary>받기 전용이고 하나뿐이다. 이 사용자와 관리자만 열 수 있다(관리자 계정이 따로 있는 PC에서는 권한 쪽이 다른 사용자다).</summary>
        internal static NamedPipeServerStream CreatePipe(string id)
        {
            var security = new PipeSecurity();
            using (var user = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            return new NamedPipeServerStream(ElevatedArguments.PipeName(id), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                MaxTotalBytes, 0, security);
        }

        internal static ProcessStartInfo StartInfo(string arguments) =>
            new ProcessStartInfo(typeof(ElevatedClient).Assembly.Location, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory,
            };

        static void StartElevated(string arguments) => Process.Start(StartInfo(arguments))?.Dispose();

        /// <summary>물어본 작업마다 마지막으로 받은 결과를 모은다.</summary>
        sealed class Reply
        {
            readonly IReadOnlyList<string> _ops;
            readonly bool _wantsApps;
            readonly Dictionary<string, OpResult> _received = new Dictionary<string, OpResult>();
            IReadOnlyList<AppUsage>? _apps;

            public Reply(IReadOnlyList<string> ops)
            {
                _wantsApps = ops.Count == 1 && ops[0] == ElevatedHost.AppUsageOp;
                _ops = _wantsApps ? new string[0] : ops.ToArray();
            }

            public void Accept(ElevatedMessage message)
            {
                if (message.Result() is OpResult result && _ops.Contains(result.Op)) _received[result.Op] = result;
                if (_wantsApps && message.AppList() is IReadOnlyList<AppUsage> apps) _apps = apps;
            }

            /// <summary>결과를 받지 못한 작업은 바뀌었는지 알 수 없다.</summary>
            public ElevatedReply Build() => new ElevatedReply(false,
                _ops.Select(op => _received.TryGetValue(op, out var r) ? r : new OpResult(op, OpStatus.Failed, false, "no result")).ToList(), _apps);

            /// <summary>권한 쪽이 시작되지 않아 바뀐 것이 없다.</summary>
            public ElevatedReply NothingRan(bool declined, string error) =>
                new ElevatedReply(declined, _ops.Select(op => new OpResult(op, OpStatus.Failed, true, error)).ToList(), null);
        }
    }
}
