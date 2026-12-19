using System;
using System.Runtime.InteropServices;

namespace InternetDoctor.Probes
{
    /// <summary>회사·학교가 관리하는 PC인지. 개인 PC에 회사 계정만 추가한 것(workplace join)은 관리가 아니다.</summary>
    internal static class ManagedPcProbe
    {
        const int SetupDomainName = 3; // NETSETUP_JOIN_STATUS.NetSetupDomainName
        const int DeviceJoin = 1;      // DSREG_JOIN_TYPE.DSREG_DEVICE_JOIN

        public static bool IsManaged() =>
            SafeRead.Value(IsDomainJoined, false) || SafeRead.Value(IsDeviceJoined, false) || SafeRead.Value(IsMdmRegistered, false);

        internal static bool IsDomainJoined()
        {
            var name = IntPtr.Zero;
            try { return NetGetJoinInformation(null, out name, out int status) == 0 && status == SetupDomainName; }
            finally { if (name != IntPtr.Zero) NetApiBufferFree(name); }
        }

        internal static bool IsDeviceJoined()
        {
            var info = IntPtr.Zero;
            try
            {
                // 가입하지 않았으면 성공이면서 info가 비어 있다. 구조체의 첫 칸이 가입 종류다.
                return NetGetAadJoinInformation(null, out info) == 0 && info != IntPtr.Zero && Marshal.ReadInt32(info) == DeviceJoin;
            }
            finally { if (info != IntPtr.Zero) NetFreeAadJoinInformation(info); }
        }

        internal static bool IsMdmRegistered() =>
            IsDeviceRegisteredWithManagement(out bool registered, 0, IntPtr.Zero) == 0 && registered;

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
