using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    internal enum OpStatus { Applied, Failed, RolledBack }

    /// <summary>Restored는 시작할 때의 상태 그대로이거나 그리로 돌아간 것을 확인했는지다. 적용된 작업은 false다.</summary>
    internal sealed record OpResult(string Op, OpStatus Status, bool Restored, string? Error);

    /// <summary>Results는 요청한 작업마다 하나다. Apps는 앱 사용량을 물었을 때만 있고, 답을 받지 못했으면 그때도 null이다.</summary>
    internal sealed record ElevatedReply(bool Declined, IReadOnlyList<OpResult> Results, IReadOnlyList<AppUsage>? Apps);

    internal interface IElevated
    {
        /// <summary>
        /// 권한 창을 한 번 띄워 작업을 맡긴다. ops는 FixOp.Encode한 글자들이거나 "app-usage" 하나다.
        /// 시작하기 전에 취소되면 예외, 시작한 뒤에 취소되면 기다리기만 그만두고 그때까지 받은 결과를 준다.
        /// </summary>
        Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct);
    }
}
