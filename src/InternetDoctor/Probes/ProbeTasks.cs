using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    internal static class ProbeTasks
    {
        static readonly object Gate = new object();
        static readonly HashSet<Task> Pending = new HashSet<Task>();

        /// <summary>버려진 작업의 예외를 관찰해 처리되지 않은 예외가 되지 않게 한다.</summary>
        public static void Observe(Task t) =>
            t.ContinueWith(x => { var _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        /// <summary>
        /// 취소 때문에 기다리기를 그만둔 작업. 스스로 끝나게 두고, 끝난 뒤(예외 포함) 정리 동작을 한 번 실행한다.
        /// 끝나기 전까지 추적하므로 <see cref="DrainAsync"/>로 모두 끝났는지 알 수 있다.
        /// </summary>
        public static void Abandon(Task t, Action cleanup)
        {
            var done = t.ContinueWith(x => { var _ = x.Exception; cleanup(); }, TaskContinuationOptions.ExecuteSynchronously);
            lock (Gate) Pending.Add(done);
            done.ContinueWith(d => { lock (Gate) Pending.Remove(d); }, TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>버려진 작업(정리 포함)이 모두 끝나면 true, 시간이 먼저 지나면 false. 프로그램을 끝내기 전에 부른다.</summary>
        public static async Task<bool> DrainAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                Task[] snapshot;
                lock (Gate) snapshot = Pending.Where(p => !p.IsCompleted).ToArray();
                if (snapshot.Length == 0) return true;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return false;
                var all = Task.WhenAll(snapshot);
                if (await Task.WhenAny(all, Task.Delay(remaining)).ConfigureAwait(false) != all) return false;
            }
        }

        /// <summary>취소 콜백에서 완료시키는 신호. 이어지는 코드는 Cancel()을 부른 스레드에서 돌지 않는다.</summary>
        public static TaskCompletionSource<bool> NewSignal() =>
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
