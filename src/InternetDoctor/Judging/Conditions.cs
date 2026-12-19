using System;
using InternetDoctor.Model;

namespace InternetDoctor.Judging
{
    /// <summary>측정값만 보는 순수 조건. 읽지 못한 값(null, 모름)은 false다.</summary>
    internal static class Conditions
    {
        public static bool AutoTuningRestricted(Measurements m)
        {
            var level = m.Pc.AutoTuning?.Level;
            return string.Equals(level, "disabled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(level, "highlyrestricted", StringComparison.OrdinalIgnoreCase)
                || string.Equals(level, "restricted", StringComparison.OrdinalIgnoreCase);
        }

        public static bool UpdateUploading(Measurements m) =>
            m.Pc.Sharing?.UploadMbps is double up && up > Thresholds.UploadMbps;

        public static bool AppUsageHigh(Measurements m) => m.Pc.UsageMbps > Thresholds.UsageMbps;

        public static bool VpnActive(Measurements m) => m.Pc.VpnActive;

        /// <param name="pcRouterSlow">PC-공유기 구간이 느린지(2.4GHz 판단에 쓴다).</param>
        public static bool WifiWeak(Measurements m, bool pcRouterSlow)
        {
            // 유선으로 쓰는 PC의 무선 장치 신호는 지금 연결과 상관없다.
            if (m.Pc.Adapter?.IsWifi != true) return false;
            var w = m.Pc.Wifi;
            if (w == null) return false;
            if (w.SignalPercent is int s && s < Thresholds.WifiSignal) return true;
            return w.Is24GHz == true && pcRouterSlow;
        }

        /// <summary>원인을 읽지 못한 값이 있는가. 있으면 원인이 없다고 말할 수 없다.</summary>
        public static bool CauseUnreadable(Measurements m)
        {
            if (m.Pc.Adapter?.IsWifi == true && (m.Pc.Wifi == null || m.Pc.Wifi.SignalPercent == null)) return true;
            if (string.Equals(m.Pc.AutoTuning?.Level, "unknown", StringComparison.OrdinalIgnoreCase)) return true;
            return m.Pc.UsageMbps == null || m.Pc.Sharing?.UploadMbps == null;
        }

        /// <summary>문제 3~7번(자동 조정, 업데이트 공유, 앱 사용량, VPN, 와이파이) 중 하나라도 있는가.</summary>
        public static bool AnyOtherCause(Measurements m, bool pcRouterSlow) =>
            AutoTuningRestricted(m) || UpdateUploading(m) || AppUsageHigh(m) || VpnActive(m) || WifiWeak(m, pcRouterSlow);
    }
}
