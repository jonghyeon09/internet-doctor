using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    /// <summary>같은 파일 이름(FileId)의 행이 몇 개인지와, 그 행들이 지금까지 다른 PC에 보낸 바이트의 합.</summary>
    internal readonly struct PeerUpload
    {
        public PeerUpload(int rows, ulong bytes) { Rows = rows; Bytes = bytes; }
        public int Rows { get; }
        public ulong Bytes { get; }
    }

    /// <summary>CIM 조회만 한다. 실패는 예외로 알리고, 모름 값으로 바꾸는 일은 부르는 쪽이 한다.</summary>
    internal static class CimReader
    {
        const string Net = @"\\.\root\StandardCimv2";
        internal const string DeliveryOptimization = @"\\.\root\Microsoft\Windows\DeliveryOptimization";
        static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(5);
        static readonly string[] PeerBytes =
            { "BytesToLanPeers", "BytesToInternetPeers", "BytesToGroupPeers", "BytesToLinkLocalPeers" };

        public static AutoTuningInfo AutoTuning() =>
            Query(Net, "SELECT * FROM MSFT_NetTCPSetting WHERE SettingName='Internet'",
                o => ToAutoTuning(ToInt(o["AutoTuningLevelLocal"]), ToInt(o["AutoTuningLevelGroupPolicy"]))).First();

        /// <summary>정책 값이 0~4면 정책이 정한 것이고(254는 정책 없음) 로컬 값보다 앞선다.</summary>
        internal static AutoTuningInfo ToAutoTuning(int local, int policy)
        {
            bool byPolicy = policy >= 0 && policy <= 4;
            return new AutoTuningInfo(LevelName(byPolicy ? policy : local), byPolicy);
        }

        static string LevelName(int level)
        {
            switch (level)
            {
                case 0: return "disabled";
                case 1: return "highlyrestricted";
                case 2: return "restricted";
                case 3: return "normal";
                case 4: return "experimental"; // normal보다 넓게 여는 값이라 제한이 아니다
                default: return "unknown";
            }
        }

        public static int? SharingMode() =>
            Query<int?>(DeliveryOptimization, "SELECT * FROM MSFT_DeliveryOptimizationConfig", o => ToInt(o["DownloadMode"])).First();

        /// <summary>FileId는 겹칠 수 있어 행 수도 함께 준다.</summary>
        public static IReadOnlyDictionary<string, PeerUpload> PeerUploads() =>
            Query(DeliveryOptimization, "SELECT * FROM MSFT_DeliveryOptimizationFile", o => (Id: (string)o["FileId"], Bytes: SumPeerBytes(o)))
                .GroupBy(f => f.Id)
                .ToDictionary(g => g.Key, g => new PeerUpload(g.Count(), g.Aggregate(0UL, (sum, f) => sum + f.Bytes)));

        static ulong SumPeerBytes(ManagementBaseObject file)
        {
            // 오래된 윈도우 10에는 일부 속성이 없을 수 있어 있는 것만 더한다
            var present = file.Properties.Cast<PropertyData>().Where(p => PeerBytes.Contains(p.Name)).ToList();
            if (present.Count == 0) throw new InvalidOperationException("no peer byte counters");
            return present.Aggregate(0UL, (sum, p) =>
                sum + Convert.ToUInt64(p.Value ?? throw new InvalidOperationException("empty counter"), CultureInfo.InvariantCulture));
        }

        public static bool SupportsGigabit(string adapterId) =>
            Query(Net, "SELECT * FROM MSFT_NetAdapterAdvancedPropertySettingData WHERE RegistryKeyword='*SpeedDuplex'",
                    o => (Id: o["InstanceID"] as string, Values: o["ValidRegistryValues"] as string[]))
                .Where(p => p.Id != null && p.Id.StartsWith(adapterId, StringComparison.OrdinalIgnoreCase))
                .Any(p => IncludesGigabit(p.Values ?? new string[0]));

        /// <summary>*SpeedDuplex 표준 값: 1~4는 10/100Mbps, 5~10은 1Gbps 이상. 2500처럼 속도를 그대로 쓰는 값도 있다.</summary>
        internal static bool IncludesGigabit(IEnumerable<string> values) =>
            values.Any(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && ((n >= 5 && n <= 10) || n >= 1000));

        static int ToInt(object? value) =>
            Convert.ToInt32(value ?? throw new InvalidOperationException("empty value"), CultureInfo.InvariantCulture);

        static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T> read)
        {
            var options = new EnumerationOptions { Timeout = QueryLimit, ReturnImmediately = true, Rewindable = false };
            var list = new List<T>();
            using (var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options))
            using (var found = searcher.Get())
                foreach (ManagementBaseObject o in found)
                    using (o) list.Add(read(o));
            return list;
        }
    }
}
