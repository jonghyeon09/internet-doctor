using System;

namespace InternetDoctor.Fixing
{
    /// <summary>설정 변경 실패. Restored는 시작할 때의 상태임을 확인했는지이고, false면 일부만 바뀐 채일 수 있다. 원래 오류는 InnerException.</summary>
    internal sealed class SettingChangeException : Exception
    {
        public SettingChangeException(bool restored, Exception cause) : base(cause.Message, cause) { Restored = restored; }

        public bool Restored { get; }
    }

    internal static class SettingChange
    {
        /// <summary>아직 아무것도 바꾸지 않은 준비 단계. 실패해도 처음 상태 그대로다.</summary>
        public static T BeforeAnyChange<T>(Func<T> prepare)
        {
            try { return prepare(); }
            catch (Exception e) { throw new SettingChangeException(true, e); }
        }

        /// <summary>바꾸고 확인한다. 실패하면 처음 상태로 돌려놓기를 시도하고, 정말 돌아갔는지 다시 읽어 예외에 담는다.</summary>
        public static void Run(Action change, Func<bool> isChanged, Action putBack, Func<bool> isRestored, StateCheck check)
        {
            try
            {
                change();
                check.Until(isChanged);
            }
            catch (Exception e)
            {
                try { putBack(); }
                catch (Exception) { } // 돌아갔는지는 명령의 결과가 아니라 다시 읽은 값으로 정한다
                throw new SettingChangeException(IsConfirmed(isRestored, check), e);
            }
        }

        static bool IsConfirmed(Func<bool> matches, StateCheck check)
        {
            try { check.Until(matches); return true; }
            catch (Exception) { return false; }
        }
    }
}
