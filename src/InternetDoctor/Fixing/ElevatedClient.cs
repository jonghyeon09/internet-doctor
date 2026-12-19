using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;
using Microsoft.Win32.SafeHandles;

namespace InternetDoctor.Fixing
{
    /// <summary>일반 권한 쪽. 권한 창을 띄우고 파이프로 결과를 받는다.</summary>
    internal sealed class ElevatedClient : IElevated
    {
        internal const int MaxLineBytes = 4 * 1024, MaxTotalBytes = 64 * 1024;
        const string ClosedEarly = "connection closed early", TooMuch = "too much output";
        const int DeclinedByUser = 1223; // ERROR_CANCELLED
        internal static readonly TimeSpan DefaultReplyLimit = TimeSpan.FromSeconds(240);
        static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(2);
        readonly Func<string, IElevatedProcess?> _start;
        readonly TimeSpan _replyLimit;

        /// <summary>ownerWindow는 권한 창을 앞에 띄울 창의 핸들을 준다. 창이 없으면 IntPtr.Zero.</summary>
        public ElevatedClient(Func<IntPtr> ownerWindow) : this(arguments => StartElevated(arguments, ownerWindow()), DefaultReplyLimit) { }

        /// <summary>start는 인수를 받아 권한 쪽을 시작하고 돌아온다. 프로세스를 알 수 없으면 null이고, 그때는 제한 시간까지 기다린다. 시험에서는 같은 프로세스 안에서 돌린다.</summary>
        internal ElevatedClient(Func<string, IElevatedProcess?> start, TimeSpan replyLimit) { _start = start; _replyLimit = replyLimit; }

        public async Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var reply = new Reply(ops);
            if (ops.Count == 0) return reply.Build(null);
            NamedPipeServerStream? pipe = null;
            IElevatedProcess? process = null;
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    string id = Guid.NewGuid().ToString("N");
                    string arguments = new ElevatedArguments(id, wasOnline, ops).ToCommandLine();
                    var server = pipe = CreatePipe(id);
                    var stopped = ProbeTasks.NewSignal();
                    // 멈출 때는 파이프를 바로 닫는다. 권한 창이 떠 있는 동안 취소되면 나중에 승인해도 연결할 곳이 없어 아무것도 하지 않고,
                    // .NET Framework가 취소하지 못하는 이미 시작한 읽기도 끝난다
                    using (stop.Token.Register(() => { server.Dispose(); stopped.TrySetResult(true); }))
                    {
                        // 먼저 기다리기 시작해야 빨리 끝난 권한 쪽의 결과를 놓치지 않는다
                        var connected = server.WaitForConnectionAsync();
                        ProbeTasks.Observe(connected);
                        process = await Task.Run(() => _start(arguments)).ConfigureAwait(false); // 권한 창에 답할 때까지 돌아오지 않는다
                        stop.CancelAfter(_replyLimit);
                        if (process != null) StopSoonAfter(process.Exited, stop);
                        string? lost = await ReceiveAsync(server, connected, stopped.Task, process?.Id, reply).ConfigureAwait(false);
                        if (lost != null && stop.IsCancellationRequested)
                            lost = ct.IsCancellationRequested ? "cancelled" : process?.Exited.IsCompleted == true ? "helper ended early" : "timed out";
                        return reply.Build(lost);
                    }
                }
                catch (Win32Exception e) when (e.NativeErrorCode == DeclinedByUser) { return reply.NothingRan(true, "declined"); }
                catch (Exception e) { return reply.NothingRan(false, e.Message); }
                finally
                {
                    pipe?.Dispose();
                    process?.Dispose();
                }
            }
        }

        /// <summary>이미 보내 둔 줄을 읽을 시간은 남긴다.</summary>
        static void StopSoonAfter(Task exited, CancellationTokenSource stop) => exited.ContinueWith(_ =>
        {
            try { stop.CancelAfter(DrainLimit); }
            catch (ObjectDisposedException) { } // 이미 다 받았다
        }, TaskScheduler.Default);

        /// <summary>끝 줄까지 받았으면 null, 아니면 잘린 까닭. 그때까지 받은 것은 남는다. 예외는 나가지 않는다.</summary>
        static async Task<string?> ReceiveAsync(NamedPipeServerStream pipe, Task connected, Task stopped, int? sender, Reply reply)
        {
            try
            {
                if (await Task.WhenAny(connected, stopped).ConfigureAwait(false) != connected) return ClosedEarly;
                await connected.ConfigureAwait(false);
                if (sender != null && !(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint client) && client == sender)) return "unexpected sender";
                return await ReadLinesAsync(pipe, reply).ConfigureAwait(false);
            }
            catch (Exception) { return ClosedEarly; }
        }

        static async Task<string?> ReadLinesAsync(PipeStream pipe, Reply reply)
        {
            var buffer = new byte[MaxLineBytes];
            var line = new MemoryStream();
            int total = 0, count;
            while ((count = await pipe.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if ((total += count) > MaxTotalBytes) return TooMuch;
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] != '\n')
                    {
                        if (line.Length == MaxLineBytes) return TooMuch;
                        line.WriteByte(buffer[i]);
                        continue;
                    }
                    var message = ElevatedMessage.TryParse(line.ToArray());
                    line.SetLength(0);
                    if (message == null) continue;
                    if (message.IsEnd) return null;
                    reply.Accept(message);
                }
            }
            return ClosedEarly;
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

        /// <summary>창 핸들은 ErrorDialog를 켜야 윈도우에 넘어간다. 권한 창이 우리 창의 것이 되어 뒤에 숨지 않게 하려는 것이다.</summary>
        internal static ProcessStartInfo StartInfo(string arguments, IntPtr owner) =>
            new ProcessStartInfo(typeof(ElevatedClient).Assembly.Location, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory,
                ErrorDialog = owner != IntPtr.Zero,
                ErrorDialogParentHandle = owner,
            };

        static IElevatedProcess? StartElevated(string arguments, IntPtr owner) => Process.Start(StartInfo(arguments, owner)) is Process p ? new ElevatedProcess(p) : null;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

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

            /// <summary>lost는 잘린 까닭, 끝까지 받았으면 null. 결과를 받지 못한 작업은 바뀌었는지 알 수 없다.</summary>
            public ElevatedReply Build(string? lost) => new ElevatedReply(false, lost == null,
                _ops.Select(op => _received.TryGetValue(op, out var r) ? r : new OpResult(op, OpStatus.Failed, false, lost ?? "no result")).ToList(), _apps, lost);

            /// <summary>권한 쪽이 시작되지 않아 바뀐 것이 없다.</summary>
            public ElevatedReply NothingRan(bool declined, string error) =>
                new ElevatedReply(declined, true, _ops.Select(op => new OpResult(op, OpStatus.Failed, true, error)).ToList(), null, error);
        }
    }
}
