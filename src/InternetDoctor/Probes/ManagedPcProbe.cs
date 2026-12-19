using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace InternetDoctor.Probes
{
    /// <summary>회사·학교가 관리하는 PC인지. 개인 PC에 회사 계정만 추가한 것(workplace join)은 관리가 아니다.</summary>
    internal static class ManagedPcProbe
    {
        const int SetupDomainName = 3; // NETSETUP_JOIN_STATUS.NetSetupDomainName
        const int DeviceJoin = 1;      // DSREG_JOIN_TYPE.DSREG_DEVICE_JOIN

        /// <summary>서로 독립된 확인. 하나라도 true면 관리 PC다.</summary>
        public static readonly IReadOnlyList<Func<bool>> Checks = new Func<bool>[] { IsDomainJoined, IsDeviceJoined, IsMdmRegistered };

        /// <summary>그 기능이 없는 윈도우면 false. 그 밖의 실패는 그대로 던진다.</summary>
        internal static bool IfSupported(Func<bool> check)
        {
            try { return check(); }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        static void Require(bool succeeded, int code)
        {
            if (!succeeded) throw new InvalidOperationException("join state unreadable: 0x" + code.ToString("X8"));
        }

        internal static bool IsDomainJoined() => IfSupported(() =>
        {
            var name = IntPtr.Zero;
            try
            {
                int error = NetGetJoinInformation(null, out name, out int status);
                Require(error == 0, error);
                return status == SetupDomainName;
            }
            finally { if (name != IntPtr.Zero) NetApiBufferFree(name); }
        });

        internal static bool IsDeviceJoined() => IfSupported(() =>
        {
            var info = IntPtr.Zero;
            try
            {
                // 가입하지 않았으면 성공(S_FALSE)이면서 info가 비어 있다. 구조체의 첫 칸이 가입 종류다.
                int result = NetGetAadJoinInformation(null, out info);
                Require(result >= 0, result);
                return info != IntPtr.Zero && Marshal.ReadInt32(info) == DeviceJoin;
            }
            finally { if (info != IntPtr.Zero) NetFreeAadJoinInformation(info); }
        });

        internal static bool IsMdmRegistered() => IfSupported(() =>
        {
            int result = IsDeviceRegisteredWithManagement(out bool registered, 0, IntPtr.Zero);
            Require(result >= 0, result);
            return registered;
        });

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);
        [DllImport("netapi32.dll")]
        static extern int NetApiBufferFree(IntPtr buffer);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        static extern int NetGetAadJoinInformation(string? tenantId, out IntPtr info);
        [DllImport("netapi32.dll")]
        static extern void NetFreeAadJoinInformation(IntPtr info);
        [DllImport("mdmregistration.dll")]
        static extern int IsDeviceRegisteredWithManagement(out bool registered, int upnLength, IntPtr upn);
    }
}
