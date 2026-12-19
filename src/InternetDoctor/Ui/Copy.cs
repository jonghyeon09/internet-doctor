using System;
using System.Globalization;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;
using InternetDoctor.Scanning;

namespace InternetDoctor.Ui
{
    /// <summary>제목 한 줄과 설명.</summary>
    internal sealed record Note(string Title, string Body);

    /// <summary>화면의 모든 문구. 전문 용어는 안쪽의 Details에만 쓴다.</summary>
    internal static class Copy
    {
        public const string AppTitle = "인터넷 진단";
        public const string AlreadyOpen = "인터넷 진단이 이미 열려 있어요. 열려 있는 창을 써 주세요.";
        public const string CannotStart = "화면을 여는 중에 문제가 생겼어요. 바뀐 설정은 없어요. 다시 실행해 보세요.";

        // 시작
        public const string StartTitle = "인터넷이 느린 곳을 찾아볼게요";
        public const string StartPromise = "1~2분 걸리고 데이터를 최대 100MB 써요. 검사만으로는 설정이 바뀌지 않아요.";
        public const string StartPrivacy = "속도를 재려고 Cloudflare, Google, KT와 사이트 4곳에 접속합니다. 결과는 이 PC에만 저장돼요.";
        public const string StartLocation = "와이파이 신호 세기를 읽으려고 할 때 윈도우가 위치 권한을 한 번 물어볼 수 있어요. 거절해도 나머지 검사는 돼요.";
        public const string ScanButton = "검사 시작";
        public const string ScanAgainButton = "다시 검사";

        // 되돌리기 기록
        public const string UndoButton = "되돌리기";
        public const string UndoDamagedNothingLeft = "예전에 바꾼 설정의 기록이 망가져서, 그 설정은 여기서 되돌릴 수 없어요. 기록 파일은 지우지 않았고, 검사는 할 수 있어요.";
        public const string UndoDamagedSomeLeft = "예전에 바꾼 설정의 기록 일부가 망가졌어요. 읽을 수 있는 것만 되돌릴 수 있어요. 기록 파일은 지우지 않았어요.";
        public const string UndoUnreadable = "지금은 되돌리기 기록을 열 수 없어요. 검사는 할 수 있지만, 기록이 열릴 때까지 설정은 바꾸지 않아요. 잠시 뒤 프로그램을 다시 열어 보세요.";
        public const string UndoAdapterMissing = "설정을 바꿨던 네트워크 장치가 지금 연결돼 있지 않아서 되돌릴 수 없어요. 장치를 다시 꽂고 프로그램을 다시 열어 주세요.";
        public static string UndoAvailable(int count) =>
            $"이 프로그램으로 바꾼 설정 {count}개를 원래 값으로 돌릴 수 있어요.";

        // 검사 중
        public const string ScanningTitle = "인터넷을 검사하고 있어요";
        public const string ScanningTip = "1~2분 걸려요. 그동안 인터넷을 쓰지 않으면 더 정확해요.";
        public const string CancelButton = "취소";
        public const string Cancelling = "검사를 멈추고 있어요";
        public const string Waiting = "기다리는 중", Measuring = "재는 중", Measured = "확인함";
        public const string MeteredTitle = "데이터 요금이 나올 수 있는 연결 같아요";
        public const string MeteredBody = "속도까지 재면 데이터를 최대 100MB 써요. 속도를 빼도 나머지는 그대로 검사해요.";
        public const string MeteredYes = "속도도 재기", MeteredNo = "속도는 빼고 검사";

        public static string Stage(ScanStage stage) => stage switch
        {
            ScanStage.Pc => "내 PC의 연결 상태를 보고 있어요",
            ScanStage.Path => "공유기와 통신사가 얼마나 빨리 답하는지 재고 있어요",
            ScanStage.Dns => "사이트 주소를 찾는 속도를 재고 있어요",
            ScanStage.Sites => "자주 쓰는 사이트 4곳에 연결해 보고 있어요",
            ScanStage.Download => "내려받기 속도를 재고 있어요",
            _ => "찾은 문제가 맞는지 한 번 더 재고 있어요",
        };

        // 구간 지도
        public const string NodePc = "내 PC", NodeRouter = "공유기", NodeIsp = "통신사", NodeSite = "사이트";

        public static string SegmentName(Segment segment) => segment switch
        {
            Segment.PcRouter => "내 PC와 공유기 사이",
            Segment.RouterIsp => "공유기와 통신사 사이",
            _ => "통신사와 사이트 사이",
        };

        public static string StatusWord(SegmentStatus status) => status switch
        {
            SegmentStatus.Normal => "정상",
            SegmentStatus.Slow => "느림",
            SegmentStatus.Broken => "끊김",
            _ => "확인할 수 없음",
        };

        // 결과
        public static string Headline(Report r)
        {
            if (r.Overall == Overall.Offline)
                return ReportJudge.BlockedByPcSettings(r) ? "PC 설정 때문에 인터넷이 안 돼요" : "인터넷이 끊겨 있어요";
            if (r.Segments[Segment.PcRouter] == SegmentStatus.Slow) return "PC와 공유기 사이가 느려요";
            if (r.Segments[Segment.RouterIsp] == SegmentStatus.Slow) return "공유기와 통신사 사이가 느려요";
            if (r.Segments[Segment.IspSite] == SegmentStatus.Slow) return "통신사와 사이트 사이가 느려요";
            if (r.Overall == Overall.Problems) return "고치면 좋을 점을 찾았어요";
            return r.Segments.Values.Contains(SegmentStatus.Unknown) ? "찾은 문제가 없어요" : "정상이에요";
        }

        public static string Speed(double? mbps) => mbps is double v
            ? $"내려받기 속도는 약 {Mega(v)}(Mbps)예요. 가입한 요금제 속도와 비교해 보세요."
            : "내려받기 속도는 확인할 수 없었어요.";

        public const string UnknownAfterPcProblem = "확인할 수 없는 구간이 있어요. PC 문제를 해결하고 다시 검사해 주세요.";
        public const string UnknownAfterSlow = "앞 구간이 느려서 그 뒤에는 확인할 수 없는 구간이 있어요. 느린 곳을 해결하고 다시 검사해 보세요.";
        public const string UnknownOrdinary = "확인할 수 없는 구간이 있어요. 검사에 답하지 않는 장비도 많아서, 그것만으로 문제라고 볼 수는 없어요.";

        public static string FixGroup(int count) => $"내 PC에서 고칠 수 있는 문제 {count}개";
        public static string FixButton(int selected) => selected == 0 ? "고칠 문제를 골라 주세요" : $"선택한 {selected}개 고치기";
        public const string FixPermission = "고치기를 누르면 윈도우가 권한을 물어볼 수 있어요. 바꾸기 전 값은 이 PC에 저장해 둬요.";
        public const string LaptopAddressServer = "카페나 학교 와이파이에서는 로그인 화면이 안 뜰 수 있어요. 그럴 때는 되돌리기를 누르세요";
        public const string ManualAddressServer = "직접 정해 둔 주소 서버가 있어서 선택을 꺼 두었어요. 차단이나 보안을 위해 정한 것이면 그대로 두세요.";
        public const string RemeasureData = "고친 뒤 속도를 다시 재느라 데이터를 최대 100MB 더 써요.";

        /// <summary>고칠 수 있는 문제의 제목과, 무엇을 바꾸는지.</summary>
        public static Note Fixable(Problem p, Measurements m) => p.Id switch
        {
            ProblemId.Dns => new Note(AddressTitle(m), ProblemJudge.DnsDead(m)
                ? $"답하는 주소 서버({ServerName(p.Detail)})로 바꿔요" : $"더 빠른 주소 서버({ServerName(p.Detail)})로 바꿔요"),
            ProblemId.Proxy => new Note(MiddleTitle(m), "중간 서버를 거치지 않고 바로 연결하게 바꿔요"),
            ProblemId.AutoTuning => new Note(LimitedTitle, "제한을 풀고 윈도우 기본값으로 돌려요"),
            _ => new Note(SharingTitle, "다른 PC로 보내는 공유를 꺼요"),
        };

        /// <summary>웹이 정말 안 되는 것을 확인하지 못했으면, 서버가 답하지 않는다고만 한다.</summary>
        static string MiddleTitle(Measurements m) => m.WebWorks == false ? "답하지 않는 중간 서버를 거치게 돼 있어요" : "정해 둔 중간 서버가 답하지 않아요";
        const string LimitedTitle = "내려받는 속도가 제한돼 있어요";
        const string SharingTitle = "윈도우 업데이트 공유가 회선을 써요";
        static string AddressTitle(Measurements m) => !ProblemJudge.DnsDead(m) ? "사이트 주소를 찾는 속도가 느려요"
            : m.NamesResolve == false ? "사이트 주소를 찾지 못하고 있어요" : "지금 쓰는 주소 서버가 답하지 않아요";
        static string ServerName(string? key) => key switch { "cloudflare" => "Cloudflare", "google" => "Google", "kt" => "KT", _ => "다른 회사" };

        /// <summary>이 프로그램이 고치지 않는 문제와 해볼 일.</summary>
        public static Note Guide(Problem p, Report r)
        {
            var pc = r.Data.Pc;
            switch (p.Id)
            {
                case ProblemId.Dns: return new Note(AddressTitle(r.Data), WhyNotAddress(r.Data));
                case ProblemId.Proxy: return new Note(MiddleTitle(r.Data), Managed);
                case ProblemId.AutoTuning: return new Note(LimitedTitle, Managed);
                case ProblemId.UpdateSharing:
                    return new Note(SharingTitle, pc.IsManaged || pc.Sharing.ByPolicy ? Managed
                        : "윈도우 설정에서 '배달 최적화'를 찾아 다른 PC의 다운로드 허용을 꺼 보세요.");
                case ProblemId.AppUsage:
                    return new Note("앱이 인터넷을 많이 쓰고 있어요", (pc.UsageMbps is double used ? $"속도를 재기 전에 이미 약 {Mega(used)}를 쓰고 있었어요. " : "")
                        + "내려받기나 영상, 게임 업데이트 중이면 끝난 뒤에 다시 검사해 보세요.");
                case ProblemId.Vpn: return new Note("VPN 때문일 수 있어요", "끄고 다시 검사해 보세요.");
                case ProblemId.Wifi:
                    return pc.Wifi?.SignalPercent is int signal && signal < Thresholds.WifiSignal
                        ? new Note("와이파이 신호가 약해요", "공유기에 가까이 가거나 5GHz 와이파이로 연결해 보세요.")
                        : new Note("와이파이가 느린 쪽(2.4GHz)에 연결돼 있어요", "와이파이 목록에 5G가 붙은 이름이 있으면 그쪽으로 연결해 보세요.");
                case ProblemId.Cable:
                    return new Note("랜선 연결 속도가 낮아요", $"지금 {Mega(pc.Adapter?.LinkMbps ?? 0)}로 연결돼 있어요. 랜선을 다시 꽂거나 다른 랜선으로 바꿔 보세요.");
                default: return Slow(r.Segments[Segment.PcRouter] == SegmentStatus.Slow ? Segment.PcRouter : Segment.RouterIsp, r);
            }
        }

        const string Managed = "회사나 학교에서 관리하는 PC일 수 있어서 여기서는 바꾸지 않아요. PC를 관리하는 사람에게 물어보세요.";

        static string WhyNotAddress(Measurements m)
        {
            var pc = m.Pc;
            return pc.VpnActive ? "VPN을 쓰는 중이라 바꾸지 않아요. VPN을 끄고 다시 검사해 보세요."
            : pc.IsManaged ? Managed
            : pc.Adapter == null ? "지금 쓰는 연결을 확인하지 못해서 바꾸지 않아요. 잠시 뒤 다시 검사해 보세요."
            : pc.Adapter.Dns.PerProfile && ProblemJudge.DnsDead(m) ? "윈도우 설정에서 이 네트워크에 직접 정해 둔 서버라 여기서는 바꾸지 않아요. 윈도우 설정의 '네트워크 및 인터넷'에서 자동으로 바꿔 보세요."
            : "직접 정해 둔 주소 서버가 있어서 바꾸지 않아요. 차단이나 보안을 위해 정한 것일 수 있어요.";
        }

        public static Note Slow(Segment segment, Report r) => segment switch
        {
            Segment.PcRouter => new Note("공유기까지 가는 길이 느려요", r.Data.Pc.Adapter?.IsWifi == true
                ? "공유기 가까이에서 다시 검사해 보세요. 그대로면 공유기를 껐다 켜 보세요."
                : "랜선을 다시 꽂고 공유기를 껐다 켠 뒤 다시 검사해 보세요."),
            Segment.RouterIsp => new Note("통신사로 가는 길이 느려요",
                "공유기를 껐다 켜고 다시 검사해 보세요. 그대로면 '자세히'에서 결과를 복사해 통신사에 문의해 보세요."),
            _ => new Note("여러 사이트가 늦게 연결돼요",
                "내 PC에서 고칠 수 있는 구간이 아니에요. 잠시 뒤 다시 검사해 보고, 계속 느리면 통신사에 문의해 보세요."),
        };

        public static Note Broken(Segment segment, PcState pc) => segment switch
        {
            Segment.PcRouter => new Note("공유기에 연결되지 않아요", (pc.Adapter?.IsWifi switch
            {
                true => "와이파이가 켜져 있고 우리 집 공유기에 연결됐는지 확인해 보세요. ",
                false => "랜선이 PC와 공유기에 끝까지 꽂혀 있는지 확인해 보세요. ",
                _ => "와이파이가 켜져 있는지, 랜선이 꽂혀 있는지 확인해 보세요. ",
            }) + "그대로면 공유기를 껐다 켜 보세요."),
            _ => new Note("공유기까지는 되는데 그다음이 끊겼어요",
                "공유기를 껐다 켜고 2~3분 뒤에 다시 검사해 보세요. 그대로면 통신사에 문의해 보세요."),
        };

        public static Note SlowSite(string host) => new Note($"{SiteName(host)} 한 곳만 늦게 연결돼요", "그 사이트 쪽 문제일 수 있어요. 잠시 뒤 다시 열어 보세요.");

        static string SiteName(string host) => host switch
        {
            "www.naver.com" => "네이버", "www.daum.net" => "다음", "www.google.com" => "구글", "www.microsoft.com" => "마이크로소프트", _ => "사이트",
        };

        // 앱 찾기
        public const string FindAppButton = "어떤 앱인지 확인";
        public const string FindAppPermission = "윈도우가 권한을 물어봐요. 설정은 바꾸지 않아요.";
        public const string FindingApp = "어떤 앱인지 재고 있어요. 윈도우가 권한을 물어보면 '예'를 눌러 주세요.";
        public const string StoppingApp = "멈추고 있어요. 윈도우 권한 창이 떠 있으면 '아니요'를 눌러 주세요.";
        public const string StopButton = "그만두기";
        public const string AppsFound = "지금 많이 쓰는 앱이에요. 필요 없는 앱이면 직접 끄고 다시 검사해 보세요.";
        public const string AppsUndetermined = "어떤 앱인지 확인할 수 없어요. 내려받기나 영상, 게임을 켜 둔 앱이 있으면 잠시 끄고 다시 검사해 보세요.";
        public const string AppsDeclined = "권한을 허용하지 않아서 앱을 확인하지 않았어요. 바뀐 것은 없어요.";
        public const string AppsNoAnswer = "답을 받지 못해서 앱을 확인하지 못했어요. 바뀐 것은 없으니 다시 눌러 보세요.";
        public const string AppsStopped = "앱 확인을 그만뒀어요. 바뀐 것은 없어요.";
        public static string AppSpeed(double mbps) => $"약 {Mega(mbps)}";

        // 고치는 중
        public const string ChangingTitle = "설정을 바꾸는 중이에요. 잠시만 기다려 주세요";
        public const string FixingBody = "윈도우가 권한을 물어보면 '예'를 눌러 주세요. 바꾼 뒤에는 나아졌는지 다시 재 볼게요.";
        public const string UndoingBody = "바꾸기 전 값으로 돌리고 있어요. 윈도우가 권한을 물어보면 '예'를 눌러 주세요.";
        public const string CannotCloseNow = "지금은 닫을 수 없어요. 설정을 다 바꾸고 나면 닫을 수 있어요.";

        public const string RemeasuringTitle = "설정은 다 바꿨어요. 나아졌는지 다시 재고 있어요";
        public const string RemeasuringBody = "이제 설정은 더 바꾸지 않아요. 다 재면 결과를 보여 드릴게요.";
        public const string CannotCloseMeasuring = "지금은 닫을 수 없어요. 나아졌는지 다 재고 나면 닫을 수 있어요.";

        // 아무것도 바꾸지 않고 돌아왔을 때
        public const string FixDeclined = "권한을 허용하지 않아서 아무것도 바꾸지 않았어요.";
        public const string FixNotSaved = "되돌릴 때 쓸 기록을 저장하지 못해서 아무것도 바꾸지 않았어요. 잠시 뒤 다시 해 보세요.";
        public const string FixStopped = "시작하기 전에 멈춰서 아무것도 바꾸지 않았어요.";
        public const string Unexpected = "예상하지 못한 문제가 생겨서 멈췄어요. 다시 해 보세요.";
        public const string UnexpectedWhileChanging = "예상하지 못한 문제가 생겨서 설정이 어디까지 바뀌었는지 확인하지 못했어요. '되돌리기'가 보이면 눌러 주세요.";
        public const string UnexpectedNothingToUndo = "예상하지 못한 문제가 생겨서 설정이 어디까지 바뀌었는지 확인하지 못했어요. 다시 검사해서 지금 상태를 확인해 보세요.";

        // 고친 뒤
        public static string AfterFixTitle(int improved, int changed, int total) =>
            total == 0 ? NothingFixed
            : improved == total ? "좋아졌어요"
            : improved > 0 ? $"{total}개 중 {improved}개가 좋아졌어요"
            : changed > 0 ? "바꿨지만 나아졌다고 말할 수는 없어요" : "고치지 못했어요";

        public const string NothingFixed = "바꾼 설정이 없어요";
        public const string AlreadyOfflineTitle = "아직 인터넷이 안 돼요";
        public const string StillOfflineTitle = "지금 인터넷이 안 돼요";
        public const string StillOfflineRouter = "공유기를 껐다 켜고 2~3분 뒤에 다시 검사해 보세요. 그대로면 통신사에 문의해 보세요.";
        public const string StillOfflineWithUndo = "이 프로그램이 바꾼 설정 때문일 수 있어요. 되돌려 볼까요?";
        public const string StillOfflineUnreadable = "되돌리기 기록을 지금 열 수 없어서, 되돌릴 설정이 남았는지 확인하지 못했어요. " + StillOfflineRouter;
        public const string AlreadyOffline = "바꾸기 전에도 인터넷이 확인되지 않았어요. " + StillOfflineRouter;
        public const string AlreadyOfflineWithUndo = AlreadyOffline + " 바꾼 설정은 되돌리기로 원래 값으로 돌릴 수 있어요.";
        public static string StillOfflineUndoLeft(int count) =>
            $"아직 되돌릴 수 있는 설정이 {count}개 있으니 되돌리기를 한 번 더 눌러 보세요. 그래도 안 되면 공유기를 껐다 켜고 다시 검사해 보세요.";
        public const string UndoAdvised = "나아지지 않은 것이 있어요. 되돌리기를 누르면 이 프로그램으로 바꾼 설정을 원래 값으로 돌려요.";
        public const string UndoAdvisedMixed = "나아지지 않은 것이 있어요. 다만 되돌리기를 누르면 좋아진 것까지 함께 원래 값으로 돌아가요.";
        public const string UndoSilentServer = "새 주소 서버가 제대로 답하지 않아서 사이트가 안 열릴 수 있어요. 되돌리기를 눌러 원래 값으로 돌려 주세요.";
        public const string UndoSilentServerMixed = "새 주소 서버가 제대로 답하지 않아서 사이트가 안 열릴 수 있어요. 되돌리기를 누르는 것이 좋지만, 좋아진 것까지 함께 원래 값으로 돌아가요.";
        public const string UndoPossible = "마음에 들지 않으면 되돌리기로 이 프로그램이 바꾼 설정을 원래 값으로 돌릴 수 있어요.";

        public static string Subject(ProblemId id) => id switch
        {
            ProblemId.Dns => "사이트 주소 찾기",
            ProblemId.Proxy => "중간 서버 연결",
            ProblemId.AutoTuning => "내려받기 속도 제한",
            _ => "윈도우 업데이트 공유",
        };

        public static string OutcomeWord(FixResult r) => r.Outcome switch
        {
            Outcome.Improved => "좋아졌어요",
            Outcome.NoChange => IsSilentServer(r) ? "새 주소 서버가 제대로 답하지 않아요" : IsSlower(r) ? "더 느려졌어요" : "차이가 없어요",
            Outcome.ChangedUnmeasured => "바꿨지만 효과는 확인할 수 없어요",
            Outcome.RolledBack => "원래대로 돌려놓았어요",
            _ => "실패했어요",
        };

        /// <param name="mayBeChanged">실패했지만 원래 값 그대로라고 확인되지 않았는지.</param>
        public static string OutcomeSentence(FixResult r, bool mayBeChanged)
        {
            switch (r.Outcome)
            {
                case Outcome.Improved: return ImprovedSentence(r);
                case Outcome.NoChange:
                    return IsSilentServer(r) ? "바꾸기는 했지만, 바꾼 서버가 사이트 주소를 제대로 알려 주지 않았어요."
                        : IsSlower(r) ? "바꾼 뒤에 다시 재 보니 더 느렸어요." : r.Id == ProblemId.Proxy
                        ? "바꿨지만 웹 사이트가 열리는 데는 차이가 없어요." : "바꿨지만 다시 재 보니 더 빨라지지 않았어요.";
                case Outcome.ChangedUnmeasured:
                    return r.Id == ProblemId.UpdateSharing ? "공유를 껐어요. 공유는 저절로 멈출 때도 있어서 효과를 따로 재지 않아요."
                        : "바꾸는 것은 끝났지만 전과 비교할 값을 재지 못했어요.";
                case Outcome.RolledBack: return "바꾼 뒤 인터넷 연결이 확인되지 않아서 바꾸기 전 값으로 돌렸어요.";
                default:
                    return mayBeChanged ? "끝까지 바꾸지 못했고, 원래 값 그대로인지도 확인하지 못했어요."
                        : "바꾸지 못했어요. 이 설정은 전과 같아요.";
            }
        }

        /// <summary>바꾼 주소 서버가 검사 때의 기준으로 죽었는지. 몇 번은 답했을 수 있다.</summary>
        public static bool IsSilentServer(FixResult r) => r.Id == ProblemId.Dns && r.Outcome == Outcome.NoChange && r.AfterIsDead;

        static string ImprovedSentence(FixResult r)
        {
            double? before = Number(r.Before), after = Number(r.After);
            switch (r.Id)
            {
                case ProblemId.Dns:
                    return before / after is double times && times >= 2 && !double.IsInfinity(times)
                        ? $"사이트 주소를 전보다 약 {times.ToString("0", CultureInfo.InvariantCulture)}배 빨리 찾아요." : "사이트 주소를 전보다 잘 찾아요.";
                case ProblemId.AutoTuning:
                    return before is double b && after is double a ? $"내려받기 속도가 약 {Mega(b)}에서 {Mega(a)}로 빨라졌어요." : "내려받기가 전보다 빨라졌어요.";
                default: return "막혀 있던 웹 사이트가 이제 열려요.";
            }
        }

        /// <summary>효과가 없다고 나왔을 때, 오히려 20% 넘게 나빠졌는지.</summary>
        static bool IsSlower(FixResult r)
        {
            if (!(Number(r.Before) is double before && Number(r.After) is double after) || before <= 0) return false;
            double limit = Thresholds.DownloadImprovedRatio;
            return r.Id == ProblemId.AutoTuning ? after < before * (1 - limit) : after > before * (1 + limit);
        }

        // 되돌린 뒤
        public const string AllUndone = "모두 원래대로 돌렸어요";
        public const string UndoFinished = "되돌리기를 마쳤어요";
        public const string UndoIncomplete = "되돌리지 못한 것이 있어요";
        public const string NothingToUndo = "되돌릴 설정이 없어요";
        public const string UndoNotSure = "기록을 다시 열지 못해서, 모두 돌아갔는지 확인하지 못했어요. 잠시 뒤 다시 검사해 보세요.";
        public static string UndoLeft(int count) => $"되돌릴 수 있는 설정이 {count}개 더 있어요. 되돌리기를 한 번 더 눌러 주세요.";
        public const string UndoneServerSilent = "설정은 모두 바꾸기 전 값으로 돌아갔어요. 그런데 원래 쓰던 주소 서버가 답하지 않아서 사이트가 열리지 않아요. 다시 검사하면 이 문제를 찾아서 다시 고칠 수 있어요.";
        public const string UndonePartlyServerSilent = "원래 쓰던 주소 서버로 돌아갔는데, 그 서버가 답하지 않아서 사이트가 열리지 않아요. 다시 검사하면 이 문제를 찾아서 다시 고칠 수 있어요.";
        public const string UndoNext = "다시 검사하면 지금 상태를 볼 수 있어요.";
        public const string UndoneWord = "원래대로 돌렸어요", UndoFailedWord = "되돌리지 못했어요", UndoSkippedWord = "건드리지 않았어요";

        public static string UndoWord(Outcome outcome) => outcome == Outcome.ChangedUnmeasured ? UndoneWord : UndoFailedWord;

        /// <param name="canRetry">이 설정을 지금 다시 되돌릴 수 있어 되돌리기 단추가 보이는지.</param>
        public static string UndoSentence(Outcome outcome, bool canRetry) => outcome switch
        {
            Outcome.ChangedUnmeasured => "바꾸기 전 값으로 돌아갔어요.",
            _ => "원래 값으로 돌아갔는지 확인하지 못했어요. " + (canRetry ? "잠시 뒤 되돌리기를 다시 눌러 보세요." : "다시 검사해서 지금 상태를 확인해 보세요."),
        };

        public static string SkippedSentence(UndoCheck check) => check == UndoCheck.AdapterMissing
            ? "그때 쓰던 랜카드나 와이파이 장치가 지금은 없어요. 다시 연결하고 검사하면 되돌릴 수 있어요."
            : "지금 값이 이 프로그램이 바꾼 값과 달라요. 다른 곳에서 바꿨거나 이미 원래 값일 수 있어서 그대로 두었어요.";

        // 자세히 화면으로 가고 오기, 복사
        public const string DetailsLink = "자세히";
        public const string BackButton = "돌아가기";
        public const string CopyButton = "결과 복사";
        public const string Copied = "복사했어요. 통신사에 문의할 때 붙여 넣으면 돼요.";
        public const string CopyFailed = "복사하지 못했어요. 다른 프로그램이 복사 기능을 쓰고 있을 수 있으니 잠시 뒤 다시 눌러 주세요.";
        public const string LinkFailed = "설정 창을 열지 못했어요. 윈도우 설정에서 '위치'를 찾아 주세요.";

        static string Mega(double mbps) => Round(mbps) + "메가";
        static string Round(double value) => value.ToString(value < 10 ? "0.#" : "0", CultureInfo.InvariantCulture);

        /// <summary>"84 ms"의 84. 없거나 숫자가 아니면 null.</summary>
        static double? Number(string? measured) =>
            double.TryParse(measured?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : (double?)null;

        /// <summary>'자세히' 화면. 여기서만 전문 용어와 단위를 그대로 쓴다.</summary>
        internal static class Details
        {
            public const string Title = "자세한 측정값";
            public const string Unknown = "확인할 수 없음", NoReply = "응답 없음";
            public const string GroupScan = "검사", GroupPath = "구간", GroupDns = "주소 찾기(DNS)", GroupSites = "사이트 연결 시간",
                GroupPc = "PC 설정", GroupFix = "고친 결과";
            public const string TakenAt = "검사 시각", Connection = "연결 방식", Wired = "유선", Wifi = "와이파이", Link = "연결 속도",
                Download = "다운로드 속도", Usage = "재기 전 PC 사용량", Gateway = "공유기", IspHop = "첫 통신사 장비", Anchor = "인터넷 기준 서버",
                CurrentDns = "지금 쓰는 DNS", Vpn = "VPN", Proxy = "프록시", AutoTuning = "TCP 자동 조정", Sharing = "업데이트 공유 업로드",
                NamesResolve = "윈도우로 주소 찾기", WebWorks = "PC 설정대로 웹 접속", Signal = "와이파이 신호", Band = "와이파이 대역", On = "켜짐", Off = "꺼짐";
            public const string WifiDenied = "와이파이 신호를 확인할 수 없음";
            public const string WifiDeniedHelp = "윈도우의 위치 권한이 꺼져 있으면 신호를 읽을 수 없어요. 권한을 켜고 다시 검사하면 신호가 보여요.";
            public const string OpenLocation = "위치 권한 설정 열기";

            /// <summary>잰 값에만 쓴다.</summary>
            public static string Works(bool value) => value ? "됨" : "안 됨";
            public static string Ms(double? value) => value is double v ? Round(v) + " ms" : Unknown;
            public static string Mbps(double? value) => value is double v ? Round(v) + " Mbps" : Unknown;
            public static string Percent(int? value) => value is int v ? v + "%" : Unknown;
            public static string Band24(bool? is24) => is24 switch { true => "2.4GHz", false => "5GHz 이상", _ => Unknown };
            public static string Ping(PingStats? p) =>
                p == null || p.Sent == 0 ? Unknown : p.Received == 0 ? NoReply : $"중앙값 {Ms(p.MedianMs)}, 손실 {p.Lost}/{p.Sent}";
            public static string Dns(DnsServerResult r) => r.Asked == 0 ? Unknown : $"{(r.Answered == 0 ? NoReply : Ms(r.MedianMs))}, 응답 {r.Answered}/{r.Asked}";
            public static string DnsName(string key) => ServerName(key) + " DNS";
            public static string ProxyState(ProxyInfo p) => !p.Enabled ? Off : p.Reachable switch { true => "켜짐, 응답함", false => "켜짐, 응답 없음", _ => "켜짐, 응답은 확인할 수 없음" };
            public static string Level(string level) => level == "unknown" ? Unknown : level;
            public static string Change(FixResult r) => r.Before == null && r.After == null ? OutcomeWord(r)
                : $"{r.Before ?? Unknown} → {(!r.AfterIsDead ? r.After ?? Unknown : r.After == null ? NoReply : r.After + ", 절반 이상 " + NoReply)}";
        }
    }
}
