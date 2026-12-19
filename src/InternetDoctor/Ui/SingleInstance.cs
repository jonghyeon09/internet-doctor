using System;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace InternetDoctor.Ui
{
    /// <summary>창을 하나만 열게 한다. 두 번째 실행은 첫 번째에 신호를 보내고 끝난다. 이름 붙은 이벤트가 있는 동안이 열려 있는 동안이다.</summary>
    internal sealed class SingleInstance : IDisposable
    {
        const int AnyProcess = -1; // ASFW_ANY
        readonly EventWaitHandle _signal;
        RegisteredWaitHandle? _waiting;

        SingleInstance(EventWaitHandle signal) { _signal = signal; }

        /// <summary>이미 열려 있으면 그 창을 부르고 null.</summary>
        public static SingleInstance? TryStart(string name)
        {
            // 관리자 권한으로 연 창도 같은 사용자의 보통 실행이 부를 수 있게 사용자를 직접 적는다
            var security = new EventWaitHandleSecurity();
            using (var user = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new EventWaitHandleAccessRule(user.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool isFirst, security);
            if (isFirst) return new SingleInstance(signal);

            AllowSetForegroundWindow(AnyProcess); // 방금 실행한 쪽만 다른 창을 앞으로 오게 허락할 수 있다
            signal.Set();
            signal.Dispose();
            return null;
        }

        /// <summary>activate는 다른 스레드에서 불린다. 듣기 전에 온 신호도 놓치지 않는다.</summary>
        public void Listen(Action activate) =>
            _waiting = ThreadPool.RegisterWaitForSingleObject(_signal, (_, __) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);

        public void Dispose()
        {
            _waiting?.Unregister(null);
            _signal.Dispose();
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
    }
}
