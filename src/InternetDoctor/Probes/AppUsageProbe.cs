using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace InternetDoctor.Probes
{
    internal sealed record AppUsage(string Name, double Mbps);

    /// <summary>연결 하나가 주고받은 바이트. After가 null이면 그사이 닫혔고, App이 null이면 이름을 모른다.</summary>
    internal sealed record AppTraffic(string? App, ulong Before, ulong? After);

    /// <summary>어떤 앱이 인터넷을 쓰는지. 관리자 권한이 필요하고 TCP만 잰다.</summary>
    internal static class AppUsageProbe
    {
        public const int MaxApps = 3;
        const double NamedShare = 0.5;
        static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
        static readonly IReadOnlyList<AppUsage> Unknown = new AppUsage[0];

        /// <summary>많이 쓰는 앱 세 개까지. 권한이 없거나 전체 사용량의 절반도 설명하지 못하면 빈 목록.</summary>
        public static async Task<IReadOnlyList<AppUsage>> MeasureAsync()
        {
            var watch = Stopwatch.StartNew();
            try
            {
                int adapter = AdapterProbe.Read().Index;
                return await MeasureAsync(new TcpStats(), () => AdapterProbe.Bytes(adapter), ProcessName, Task.Delay, () => watch.Elapsed).ConfigureAwait(false);
            }
            catch (Exception) { return Unknown; }
        }

        internal static async Task<IReadOnlyList<AppUsage>> MeasureAsync(ITcpStats stats, Func<ulong> adapterBytes, Func<int, string?> appName,
            Func<TimeSpan, Task> wait, Func<TimeSpan> clock)
        {
            var turnedOn = new List<TcpConnection>();
            try
            {
                var connections = new List<TcpConnection>();
                foreach (var c in stats.Connections())
                {
                    var state = stats.Read(c);
                    if (state == null) continue;
                    if (!state.Collecting)
                    {
                        if (stats.SetCollecting(c, true) != 0) continue;
                        turnedOn.Add(c);
                    }
                    connections.Add(c);
                }
                if (connections.Count == 0) return Unknown;

                var names = connections.Select(c => c.Pid).Distinct().ToDictionary(pid => pid, appName);
                ulong adapterBefore = adapterBytes();
                var start = clock();
                var before = connections.Select(c => Bytes(stats, c)).ToList();
                await wait(Window).ConfigureAwait(false);
                ulong adapterAfter = adapterBytes();
                double seconds = (clock() - start).TotalSeconds;
                var traffic = connections.Zip(before, (c, b) => b is ulong first ? new AppTraffic(names[c.Pid], first, Bytes(stats, c)) : null)
                    .Where(t => t != null).Select(t => t!).ToList();
                return Top(traffic, adapterBefore, adapterAfter, seconds);
            }
            finally
            {
                foreach (var c in turnedOn) stats.SetCollecting(c, false);
            }
        }

        static ulong? Bytes(ITcpStats stats, TcpConnection c) => stats.Read(c) is TcpReading r && r.Collecting ? r.Bytes : (ulong?)null;

        /// <summary>이름을 아는 앱의 합이 어댑터 사용량의 절반에 못 미치면(UDP를 쓰는 앱 등) 엉뚱한 앱을 말하게 되므로 빈 목록.</summary>
        internal static IReadOnlyList<AppUsage> Top(IReadOnlyList<AppTraffic> traffic, ulong adapterBefore, ulong adapterAfter, double seconds)
        {
            if (!(PcStateProbe.UsageMbps(adapterBefore, adapterAfter, seconds) is double total)) return Unknown;
            var apps = traffic
                .Where(t => t.App != null && t.After > t.Before)
                .GroupBy(t => t.App!, StringComparer.OrdinalIgnoreCase)
                .Select(g => new AppUsage(g.Key, g.Sum(t => PcStateProbe.UsageMbps(t.Before, t.After!.Value, seconds) ?? 0)))
                .OrderByDescending(a => a.Mbps).ToList();
            return apps.Sum(a => a.Mbps) < total * NamedShare ? Unknown : apps.Take(MaxApps).ToList();
        }

        /// <summary>이미 끝난 프로세스면 null.</summary>
        static string? ProcessName(int pid) => SafeRead.Value<string?>(() =>
        {
            using (var process = Process.GetProcessById(pid)) return process.ProcessName;
        }, null);
    }
}
