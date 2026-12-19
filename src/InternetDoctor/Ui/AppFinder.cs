using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Fixing;

namespace InternetDoctor.Ui
{
    internal sealed record AppRow(string Name, string Speed);

    /// <summary>"어떤 앱인지 확인"의 진행과 답. 결과 화면의 안내 안에 보인다.</summary>
    internal sealed class AppFinder : Observable
    {
        const int MaxName = 30;
        static readonly AppRow[] None = new AppRow[0];
        bool _isFinding;
        string? _message;
        IReadOnlyList<AppRow> _apps = None;

        public bool IsFinding { get => _isFinding; private set => Set(ref _isFinding, value); }
        public string? Message { get => _message; private set => Set(ref _message, value); }
        public IReadOnlyList<AppRow> Apps { get => _apps; private set => Set(ref _apps, value); }

        public void Begin()
        {
            IsFinding = true;
            Show(Copy.FindingApp, None);
        }

        /// <summary>그만두기를 눌렀지만 권한 창이 닫히거나 재기가 끝나야 멈춘다.</summary>
        public void Stopping() => Message = Copy.StoppingApp;

        public void End(string message) { IsFinding = false; Show(message, None); }

        /// <summary>목록이 없으면 답이 오지 않은 것이고, 비어 있으면 쟀지만 알 수 없는 것이다.</summary>
        public void End(ElevatedReply reply)
        {
            IsFinding = false;
            if (reply.Apps == null) Show(reply.Declined ? Copy.AppsDeclined : Copy.AppsNoAnswer, None);
            else if (reply.Apps.Count == 0) Show(Copy.AppsUndetermined, None);
            else Show(Copy.AppsFound, reply.Apps.Select(a => new AppRow(Trim(a.Name), Copy.AppSpeed(a.Mbps))).ToList());
        }

        void Show(string message, IReadOnlyList<AppRow> apps) { Apps = apps; Message = message; }

        /// <summary>앱 이름은 밖에서 온 글자다. 줄바꿈과 방향 기호를 빼고 줄인다.</summary>
        static string Trim(string name)
        {
            string whole = ElevatedMessage.Clean(name, ElevatedMessage.MaxNameLength), kept = ElevatedMessage.Clean(whole, MaxName);
            return kept.Length < whole.Length ? kept + "…" : kept;
        }
    }
}
