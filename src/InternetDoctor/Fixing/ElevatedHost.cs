using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>관리자 권한으로 다시 띄운 쪽. 정해진 작업만 하고 결과를 파이프로 보낸 뒤 끝난다. 화면은 만들지 않는다.</summary>
    internal static class ElevatedHost
    {
        public const string AppUsageOp = "app-usage";
        internal const int Finished = 0, BadArguments = 2, NotConnected = 3; // 종료 코드
        internal const int MaxOps = 8;
        const int OnlineChecks = 3;
        static readonly TimeSpan OnlineInterval = TimeSpan.FromSeconds(3), ConnectLimit = TimeSpan.FromSeconds(10), DrainLimit = TimeSpan.FromSeconds(5);

        public static int Run(string[] args)
        {
            int code = Task.Run(() => RunAsync(args, new WindowsSettings(), AppUsageProbe.MeasureAsync, Task.Delay, ConnectLimit)).GetAwaiter().GetResult();
            ProbeTasks.DrainAsync(DrainLimit).GetAwaiter().GetResult(); // 남은 네이티브 호출이 있는 채로 끝내지 않는다
            return code;
        }

        /// <summary>듣는 쪽이 없으면 결과를 알릴 수 없으므로 아무것도 하지 않는다.</summary>
        internal static async Task<int> RunAsync(string[] args, ISettings settings, Func<Task<IReadOnlyList<AppUsage>>> appUsage,
            Func<TimeSpan, Task> wait, TimeSpan connectLimit)
        {
            var request = ElevatedArguments.TryParse(args);
            if (request == null) return BadArguments;
            using (var pipe = new NamedPipeClientStream(".", ElevatedArguments.PipeName(request.Pipe), PipeDirection.Out,
                PipeOptions.None, TokenImpersonationLevel.Anonymous))
            {
                try { pipe.Connect((int)connectLimit.TotalMilliseconds); }
                catch (Exception) { return NotConnected; }

                if (request.Ops.Count == 1 && request.Ops[0] == AppUsageOp) await SendAppUsageAsync(pipe, appUsage).ConfigureAwait(false);
                else await ExecuteAsync(request.Ops, request.WasOnline, settings, r => Send(pipe, ElevatedMessage.From(r)), wait).ConfigureAwait(false);
                Send(pipe, ElevatedMessage.End());
            }
            return Finished;
        }

        /// <summary>재지 못하면 목록 없이 끝낸다. 빈 목록은 "쟀지만 어떤 앱인지 모름"이다.</summary>
        static async Task SendAppUsageAsync(PipeStream pipe, Func<Task<IReadOnlyList<AppUsage>>> appUsage)
        {
            try { Send(pipe, ElevatedMessage.From(await appUsage().ConfigureAwait(false))); }
            catch (Exception) { }
        }

        /// <summary>듣는 쪽이 사라졌으면 false.</summary>
        static bool Send(PipeStream pipe, ElevatedMessage message)
        {
            try
            {
                var line = message.ToLine();
                pipe.Write(line, 0, line.Length);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// 작업을 차례로 하고, 되던 인터넷이 끊겼으면 바꾼 것을 역순으로 되돌린다. 하나라도 허용되지 않은 작업이면 아무것도 하지 않는다.
        /// report는 결과가 정해질 때마다 부르고(되돌리면 같은 작업을 다시 부른다), false를 주면 남은 작업을 시작하지 않는다.
        /// </summary>
        public static async Task<IReadOnlyList<OpResult>> ExecuteAsync(IReadOnlyList<string> ops, bool wasOnline, ISettings s,
            Func<OpResult, bool>? report = null, Func<TimeSpan, Task>? wait = null)
        {
            var results = new OpResult[ops.Count];
            bool isHeard = true;
            void Set(int i, OpStatus status, bool restored, string? error)
            {
                results[i] = new OpResult(ops[i], status, restored, error);
                if (report != null && !report(results[i])) isHeard = false;
            }

            var parsed = ops.Select(FixOp.TryParse).ToList();
            if (ops.Count > MaxOps || ops.Distinct().Count() != ops.Count || !parsed.All(IsAllowed))
            {
                for (int i = 0; i < ops.Count; i++) Set(i, OpStatus.Failed, true, "list rejected");
                return results;
            }

            var changed = new Stack<(int Index, FixOp Before)>(); // 일부만 바뀌었을 수 있는 것도 넣는다
            for (int i = 0; i < ops.Count; i++)
            {
                if (!isHeard) { Set(i, OpStatus.Failed, true, "not started"); continue; }
                FixOp before;
                try { before = parsed[i]!.Current(s); }
                catch (Exception e) { Set(i, OpStatus.Failed, true, e.Message); continue; }
                try
                {
                    s.Apply(parsed[i]!);
                    changed.Push((i, before));
                    Set(i, OpStatus.Applied, false, null);
                }
                catch (Exception e)
                {
                    bool restored = (e as SettingChangeException)?.Restored ?? false;
                    if (!restored) changed.Push((i, before));
                    Set(i, OpStatus.Failed, restored, e.Message);
                }
            }

            if (changed.Count == 0 || !wasOnline || await IsOnlineAsync(s, wait ?? Task.Delay).ConfigureAwait(false)) return results;
            foreach (var (i, before) in changed)
            {
                bool restored = TryApply(s, before);
                if (results[i].Status == OpStatus.Applied) Set(i, OpStatus.RolledBack, restored, null);
                else Set(i, OpStatus.Failed, restored, results[i].Error);
            }
            return results;
        }

        /// <summary>정확한 DNS 상태는 일반 쪽이 정해 보내므로 후보 이름은 받지 않는다.</summary>
        static bool IsAllowed(FixOp? op) => op != null && op.NeedsAdmin && !(op is SetDnsCandidate);

        /// <summary>여기서 실패한 예외의 Restored는 바뀐 값으로 남았다는 뜻이므로 쓰지 않는다.</summary>
        static bool TryApply(ISettings s, FixOp before)
        {
            try { s.Apply(before); return true; }
            catch (Exception) { return false; }
        }

        /// <summary>잠깐 끊긴 것일 수 있어 몇 번 다시 확인한다.</summary>
        internal static async Task<bool> IsOnlineAsync(ISettings s, Func<TimeSpan, Task> wait)
        {
            for (int i = 0; i < OnlineChecks; i++)
            {
                if (i > 0) await wait(OnlineInterval).ConfigureAwait(false);
                try { if (await s.IsOnlineAsync().ConfigureAwait(false)) return true; }
                catch (Exception) { } // 확인하지 못한 것은 된다고 보지 않는다
            }
            return false;
        }
    }
}
