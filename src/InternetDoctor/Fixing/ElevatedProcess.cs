using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    /// <summary>시작한 권한 쪽 프로세스. 결과를 다 받을 때까지 들고 있다가 닫는다.</summary>
    internal interface IElevatedProcess : IDisposable
    {
        /// <summary>알 수 없으면 null.</summary>
        int? Id { get; }
        /// <summary>프로세스가 끝나면 완료된다. 끝난 것을 알 수 없으면 완료되지 않는다.</summary>
        Task Exited { get; }
    }

    internal sealed class ElevatedProcess : IElevatedProcess
    {
        readonly Process _process;
        readonly TaskCompletionSource<bool> _exited = ProbeTasks.NewSignal();

        /// <summary>권한이 더 높은 프로세스라 막힐 수 있으므로, 알아내지 못한 것은 모름으로 둔다.</summary>
        public ElevatedProcess(Process process)
        {
            _process = process;
            Id = SafeRead.Value<int?>(() => GetProcessId(process.Handle) is uint id && id != 0 ? (int)id : null, null);
            process.Exited += (_, __) => _exited.TrySetResult(true);
            try { process.EnableRaisingEvents = true; }
            catch (Exception) { }
        }

        public int? Id { get; }
        public Task Exited => _exited.Task;
        public void Dispose() => _process.Dispose();

        [DllImport("kernel32.dll")] static extern uint GetProcessId(IntPtr process);
    }
}
