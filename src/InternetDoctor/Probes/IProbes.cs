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
        /// <summary>윈도우를 통해(예비 DNS 서버까지 쓰고, 저장된 답은 빼고) 이름이 풀리는지. 알 수 없으면 null.</summary>
        Task<bool?> NamesResolveAsync(CancellationToken ct);
        /// <summary>브라우저처럼 시스템 프록시 설정을 따르는 웹 접속이 되는지. 알 수 없으면 null.</summary>
        Task<bool?> WebWorksAsync(CancellationToken ct);
    }
}
