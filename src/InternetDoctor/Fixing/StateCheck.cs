using System;
using System.Diagnostics;
using System.Threading;

namespace InternetDoctor.Fixing
{
    /// <summary>바꾼 값이 다시 읽힐 때까지 잠깐 기다리며 확인한다. 시계와 기다리기는 시험에서 바꿔 넣는다.</summary>
    internal sealed class StateCheck
    {
        internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromMilliseconds(250);
        readonly Func<TimeSpan> _clock;
        readonly Action<TimeSpan> _wait;

        public StateCheck(Func<TimeSpan> clock, Action<TimeSpan> wait) { _clock = clock; _wait = wait; }

        public static StateCheck Real()
        {
            var watch = Stopwatch.StartNew();
            return new StateCheck(() => watch.Elapsed, Thread.Sleep);
        }

        /// <summary>matches가 참이 되면 돌아온다. 읽기 실패는 "아직"으로 보고, 시간이 지나면 마지막 시도의 오류를 던진다.</summary>
        public void Until(Func<bool> matches)
        {
            var start = _clock();
            while (true)
            {
                try
                {
                    if (matches()) return;
                    if (_clock() - start >= Limit) throw new InvalidOperationException("value is not as requested");
                }
                catch (Exception) when (_clock() - start < Limit) { }
                _wait(Interval);
            }
        }
    }
}
