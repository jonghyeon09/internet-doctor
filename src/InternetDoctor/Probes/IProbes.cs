using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Model;

namespace InternetDoctor.Probes
{
    internal interface IProbes
    {
        Task<PcState> ReadPcAsync(CancellationToken ct);
        Task<PathMeasure> MeasurePathAsync(PcState pc, CancellationToken ct);
        Task<DnsMeasure> MeasureDnsAsync(PcState pc, CancellationToken ct);
        Task<IReadOnlyList<SiteMeasure>> MeasureSitesAsync(CancellationToken ct);
        Task<double?> MeasureDownloadAsync(CancellationToken ct);
    }
}
