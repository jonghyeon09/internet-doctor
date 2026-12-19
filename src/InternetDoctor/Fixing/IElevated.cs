using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Probes;

namespace InternetDoctor.Fixing
{
    internal enum OpStatus { Applied, Failed, RolledBack }

    /// <summary>Restored는 시작할 때의 상태 그대로이거나 그리로 돌아간 것을 확인했는지다. 적용된 작업은 false다.</summary>
    internal sealed record OpResult(string Op, OpStatus Status, bool Restored, string? Error);

    /// <summary>
    /// Finished는 결과가 마지막 상태인지다. 권한 쪽이 끝까지 마쳤거나(끝 줄을 받음) 아예 시작되지 않아 바뀐 것이 없으면(거절 포함) true다.
    /// 시간 초과, 취소, 끊김처럼 중간에 잘렸으면 false이고, 적용됐다고 한 작업도 그 뒤에 되돌려졌을 수 있다.
    /// Results는 요청한 작업마다 하나다. Apps는 앱 사용량을 물었을 때만 있고, 답을 받지 못했으면 그때도 null이다.
    /// Error는 시작되지 않았거나 잘린 까닭이고, 끝까지 마쳤으면 null이다.
    /// </summary>
    internal sealed record ElevatedReply(bool Declined, bool Finished, IReadOnlyList<OpResult> Results, IReadOnlyList<AppUsage>? Apps, string? Error);

    internal interface IElevated
    {
        /// <summary>
        /// 권한 창을 한 번 띄워 작업을 맡긴다. ops는 FixOp.Encode한 글자들이거나 "app-usage" 하나다.
        /// wasOnline이 true면 바꾼 뒤 인터넷이 끊겼을 때 모두 되돌린다. 원래 안 되던 PC와, 되돌리기처럼 끊겨도 그대로 두어야 하는 일에는 false를 준다.
        /// 시작하기 전에 취소되면 예외, 시작한 뒤에 취소되면 기다리기만 그만두고 그때까지 받은 결과를 준다.
        /// </summary>
        Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct);
    }
}
