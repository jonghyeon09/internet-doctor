using System;
using System.Runtime.InteropServices;

namespace InternetDoctor.Probes
{
    internal static class NetworkCostProbe
    {
        const uint Fixed = 2, Variable = 4; // NLM_CONNECTION_COST_FIXED, _VARIABLE

        /// <summary>지금 연결이 데이터 통신 연결(사용량에 따라 요금이 나오거나 한도가 있음)인지.</summary>
        public static bool IsMetered()
        {
            var manager = new NetworkListManager();
            try
            {
                ((INetworkCostManager)manager).GetCost(out uint cost, IntPtr.Zero);
                return (cost & (Fixed | Variable)) != 0;
            }
            finally { Marshal.ReleaseComObject(manager); }
        }

        [ComImport, Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
        class NetworkListManager { }

        // 첫 메서드만 쓰므로 나머지는 선언하지 않는다
        [ComImport, Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface INetworkCostManager
        {
            void GetCost(out uint cost, IntPtr destination);
        }
    }
}
