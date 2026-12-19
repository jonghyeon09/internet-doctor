using System;
using System.Collections.Concurrent;
using System.Threading;

namespace InternetDoctor.Tests.Scanning
{
    /// <summary>UI 스레드처럼 한 스레드에서만 일을 처리하는 SynchronizationContext.</summary>
    internal sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        readonly BlockingCollection<(SendOrPostCallback, object?)> queue = new BlockingCollection<(SendOrPostCallback, object?)>();
        readonly Thread thread;
        public int ThreadId => thread.ManagedThreadId;

        public SingleThreadContext()
        {
            thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (cb, state) in queue.GetConsumingEnumerable()) cb(state);
            }) { IsBackground = true };
            thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
        public void Dispose() => queue.CompleteAdding();
    }
}
