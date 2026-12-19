using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InternetDoctor.Fixing;
using InternetDoctor.Model;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui
{
    /// <summary>화면이 쓰는 기능 전부. 화면은 이것 말고 설정이나 측정을 직접 건드리지 않는다.</summary>
    internal interface IDoctor
    {
        /// <summary>파일이 잠겨 있으면 잠깐 기다릴 수 있다.</summary>
        UndoLoad LoadUndo();
        Task<Report> ScanAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct);
        Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, CancellationToken ct);
        Task<FixRun> UndoAsync(CancellationToken ct);
        /// <summary>권한 창을 띄워 어떤 앱이 인터넷을 쓰는지 잰다. 설정은 바꾸지 않는다.</summary>
        Task<ElevatedReply> FindAppAsync(CancellationToken ct);
        /// <summary>취소된 측정이 스스로 끝나기를 잠깐 기다린다. 프로그램을 끝내기 전에 부른다.</summary>
        Task DrainAsync();
    }
}
