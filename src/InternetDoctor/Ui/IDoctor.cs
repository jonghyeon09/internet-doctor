using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui
{
    /// <summary>되돌리기 파일과, 그중 지금 바로 되돌릴 수 있는 항목. 나머지는 파일에 그대로 둔다.
    /// IsAdapterMissing은 설정을 바꾼 네트워크 장치가 지금 없어서 되돌릴 수 없는 항목이 있는지다.</summary>
    internal sealed record UndoState(UndoLoad File, IReadOnlyList<UndoEntry> Ready, bool IsAdapterMissing = false)
    {
        public static readonly UndoState Nothing = new UndoState(new UndoLoad(new UndoEntry[0], false), new UndoEntry[0]);
    }

    /// <summary>화면이 쓰는 기능 전부. 화면은 이것 말고 설정이나 측정을 직접 건드리지 않는다.</summary>
    internal interface IDoctor
    {
        /// <summary>파일이 잠겨 있으면 잠깐 기다리고 지금 설정도 읽으므로 화면 스레드에서 부르지 않는다.</summary>
        UndoState LoadUndo();
        /// <summary>와이파이 장치가 있는 PC인지. 검사 때 윈도우가 위치 권한을 물어볼 수 있다. 화면 스레드에서 부르지 않는다.</summary>
        bool HasWifi();
        Task<Report> ScanAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct);
        /// <param name="remeasuring">설정을 다 바꾸고 다시 재기 시작한 문제를 알린다.</param>
        Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, IProgress<ProblemId> remeasuring, CancellationToken ct);
        Task<FixRun> UndoAsync(CancellationToken ct);
        /// <summary>권한 창을 띄워 어떤 앱이 인터넷을 쓰는지 잰다. 설정은 바꾸지 않는다.</summary>
        Task<ElevatedReply> FindAppAsync(CancellationToken ct);
        /// <summary>취소된 측정이 스스로 끝나기를 잠깐 기다린다. 프로그램을 끝내기 전에 부른다.</summary>
        Task DrainAsync();
    }
}
