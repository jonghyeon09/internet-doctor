using System;
using System.Threading;
using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    /// <summary>값 하나를 읽는 경계. 실패하면 "모름" 값을 주고, 밖으로 나가는 예외는 취소뿐이다.</summary>
    internal static class SafeRead
    {
        static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(5);

        public static T Value<T>(Func<T> read, T unknown)
        {
            try { return read(); }
            catch (Exception) { return unknown; }
        }

        /// <summary>막힐 수 있는 읽기를 전용 스레드에서 한다. 취소나 시간 초과면 기다리기만 그만두고 스스로 끝나게 둔다.</summary>
        public static async Task<T> RunAsync<T>(Func<T> read, T unknown, CancellationToken ct, TimeSpan? limit = null)
        {
            ct.ThrowIfCancellationRequested();
            var work = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var stop = ProbeTasks.NewSignal();
            using (var limited = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (limited.Token.Register(() => stop.TrySetResult(true)))
            {
                limited.CancelAfter(limit ?? DefaultLimit);
                if (await Task.WhenAny(work, stop.Task).ConfigureAwait(false) != work)
                {
                    ProbeTasks.Abandon(work, () => { });
                    ct.ThrowIfCancellationRequested();
                    return unknown;
                }
            }
            if (work.Status == TaskStatus.RanToCompletion) return work.Result;
            ProbeTasks.Observe(work);
            return unknown;
        }
    }
}
