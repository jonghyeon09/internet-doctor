using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    internal static class ProbeTasks
    {
        /// <summary>버려진 작업의 예외를 관찰해 처리되지 않은 예외가 되지 않게 한다.</summary>
        public static void Observe(Task t) =>
            t.ContinueWith(x => { var _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        /// <summary>작업이 어떻게 끝나든(예외 포함) 끝난 뒤 정리 동작을 한 번 실행한다.</summary>
        public static void AfterCompletion(Task t, System.Action cleanup) =>
            t.ContinueWith(x => { var _ = x.Exception; cleanup(); }, TaskContinuationOptions.ExecuteSynchronously);

        /// <summary>취소 콜백에서 완료시키는 신호. 이어지는 코드는 Cancel()을 부른 스레드에서 돌지 않는다.</summary>
        public static TaskCompletionSource<bool> NewSignal() =>
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
