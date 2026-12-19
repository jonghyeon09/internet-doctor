using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;

namespace InternetDoctor.Tests.Fixing
{
    /// <summary>권한 창 없이, 진짜 권한 쪽과 같은 코드로 가짜 설정을 바꾼다.</summary>
    internal sealed class FakeElevated : IElevated
    {
        readonly FakeSettings _settings;
        public readonly List<(string[] Ops, bool WasOnline)> Calls = new List<(string[], bool)>();
        public bool Decline;
        public Action? Before, After;
        public Func<ElevatedReply, ElevatedReply> Reply = r => r;
        /// <summary>권한 창이 떠 있는 동안 취소되면, 진짜처럼 예외 없이 잘린 답을 준다.</summary>
        public CancellationTokenSource? CancelAtPrompt;

        public FakeElevated(FakeSettings settings) { _settings = settings; }

        public async Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct)
        {
            Calls.Add((ops.ToArray(), wasOnline));
            Before?.Invoke();
            if (CancelAtPrompt != null)
            {
                CancelAtPrompt.CancelAfter(20);
                await Task.WhenAny(Task.Delay(Timeout.Infinite, ct));
                return new ElevatedReply(false, false, ops.Select(o => new OpResult(o, OpStatus.Failed, false, "cancelled")).ToList(), null, "cancelled");
            }
            ct.ThrowIfCancellationRequested();
            if (Decline) return new ElevatedReply(true, true, ops.Select(o => new OpResult(o, OpStatus.Failed, true, "declined")).ToList(), null, "declined");
            var results = await ElevatedHost.ExecuteAsync(ops, wasOnline, _settings, null, _ => Task.CompletedTask);
            After?.Invoke();
            return Reply(new ElevatedReply(false, true, results, null, null));
        }
    }
}
