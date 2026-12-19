using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    /// <summary>이 PC에서 실제로 재는 구현. 각 측정을 이어 주기만 한다.</summary>
    internal sealed class WindowsProbes : IProbes
    {
        static readonly DnsConfig NoDns = new DnsConfig(new string[0], new string[0], false, false, false);

        public Task<PcState> ReadPcAsync(CancellationToken ct) => PcStateProbe.ReadAsync(ct);
        public Task<PathMeasure> MeasurePathAsync(PcState pc, CancellationToken ct) => RouteProbe.MeasureAsync(pc.Adapter?.Gateway, ct);
        public Task<DnsMeasure> MeasureDnsAsync(PcState pc, CancellationToken ct) => DnsProbe.MeasureAsync(pc.Adapter?.Dns ?? NoDns, ct);
        public Task<IReadOnlyList<SiteMeasure>> MeasureSitesAsync(CancellationToken ct) => SiteProbe.MeasureAsync(ct);
        public Task<double?> MeasureDownloadAsync(CancellationToken ct) => DownloadProbe.MeasureAsync(ct);
        public Task<bool?> NamesResolveAsync(CancellationToken ct) => OnlineCheck.NamesResolveAsync(ct);
        public async Task<bool?> WebWorksAsync(CancellationToken ct) => await WebCheck.WorksAsync(ct).ConfigureAwait(false);
    }
}
