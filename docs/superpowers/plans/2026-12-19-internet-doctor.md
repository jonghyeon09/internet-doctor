# 인터넷 진단 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 윈도우 PC에서 인터넷이 느린 구간과 원인을 보여주고, 고른 문제만 고치고 되돌릴 수 있는 exe 하나를 만든다.

**Architecture:** 측정(`Probes`), 판정(`Judging`), 변경(`Fixing`), 화면(`Ui`)을 나눈다. 판정은 `Measurements`만 받는 순수 함수라서 가짜 값으로 시험한다. 평소에는 일반 권한으로 실행하고, 권한이 필요한 작업만 같은 exe를 `--elevated`로 한 번 더 띄워 명명된 파이프로 결과를 받는다.

**Tech Stack:** C#(LangVersion latest), WPF, .NET Framework 4.8, xUnit. 빌드는 .NET 10 SDK.

**Spec:** `docs/superpowers/specs/2026-12-19-internet-doctor-design.md`, 화면 시안 `docs/superpowers/specs/2026-12-19-result-layout-mockup.html`(시안 A)

## Global Constraints

- 결과물은 `InternetDoctor.exe` 하나. 옆에 별도 DLL이 없어야 하므로 실행 프로젝트에는 런타임 NuGet 패키지를 넣지 않는다. 윈도우에 들어 있는 어셈블리(`System.Management`, `System.Runtime.Serialization` 등)만 쓴다.
- 대상: 윈도우 10 1903 이후(x64), 윈도우 11. 한국어, 밝은 테마만.
- 정상인 PC에서는 어떤 설정도 바꾸지 않는다. 사용자가 고르지 않은 것도 바꾸지 않는다.
- 측정값을 판정할 수 없으면 `Unknown`이다. 추측해서 `Slow`나 `Normal`로 만들지 않는다.
- 다운로드 1회 최대 4초·50MB, 검사 1회 합계 최대 100MB, 고친 뒤 재측정 최대 100MB. 다운로드 중에는 다른 측정을 하지 않는다.
- 전문 용어(DNS, 프록시, TCP, ms)는 '자세히'와 '결과 복사'에만 쓴다.
- 외부로 결과를 보내지 않는다. 저장 위치는 `%LOCALAPPDATA%\InternetDoctor\`뿐이다.
- 개발 중 이 PC의 실제 네트워크 설정을 바꾸는 실행은 사용자가 그 자리에서 허락했을 때만 한다. 자동 테스트는 설정을 바꾸지 않는다.
- 커밋 메시지 끝에 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`를 넣는다.

## Review Focus

1. **로그인 전 공용 와이파이:** 다운로드 요청에 로그인 페이지(HTML)가 돌아온다. 속도는 "느림"이 아니라 "확인할 수 없음"이어야 한다. → Task 4
2. **고친 뒤 네트워크가 바뀜:** USB 랜카드를 뽑았거나 다른 어댑터를 쓴다. 되돌리기는 원래 어댑터를 찾고, 없으면 다른 어댑터를 건드리지 않고 알려야 한다. → Task 7
3. **되돌리기 파일 손상:** 저장 중 전원이 꺼졌다. 프로그램은 정상 실행되고 파일을 지우지 않은 채 되돌릴 수 없음을 알려야 한다. → Task 7
4. **고치는 중 창 닫기나 두 번 누르기:** 작업이 두 번 실행되거나 중간에 끊기면 안 된다. → Task 10
5. **가상 어댑터:** Hyper-V `vEthernet`이 기본 경로인 PC를 VPN으로 잘못 알리면 안 된다. → Task 5

## 확인해 둔 사실 (2026-12-19, 이 PC, 일반 권한, 읽기만)

- .NET SDK와 4.8 참조 어셈블리가 없다. SDK 설치가 필요하고, 참조 어셈블리는 빌드할 때 NuGet `Microsoft.NETFramework.ReferenceAssemblies`로 받는다.
- `root\StandardCimv2`의 `MSFT_NetTCPSetting`(SettingName `Internet`): `AutoTuningLevelLocal` 0 Disabled, 1 HighlyRestricted, 2 Restricted, 3 Normal. `AutoTuningLevelGroupPolicy`가 254면 정책 없음.
- `root\Microsoft\Windows\DeliveryOptimization`의 `MSFT_DeliveryOptimizationConfig.DownloadMode`와 `MSFT_DeliveryOptimizationFile.BytesTo*Peers`를 쓰는 조회가 일반 권한으로 된다. 변경은 정적 메서드 `SetDownloadMode(byte)`, 0이 공유 안 함.
- `MSFT_NetAdapterAdvancedPropertySettingData`의 `*SpeedDuplex` `ValidRegistryValues`에 `6`(1Gbps)이나 `2500`이 나온다.
- 이 PC의 두 번째 경로 장비는 사설 주소다. 사설 주소만으로 "공유기 두 대"라고 판정하면 안 된다.
- [Microsoft 문서](https://learn.microsoft.com/windows/win32/nativewifi/wi-fi-access-location-changes): `WlanQueryInterface(current_connection)` 등은 위치 권한이 없으면 `ERROR_ACCESS_DENIED`(5)를 준다.
- `https://speed.cloudflare.com/__down?bytes=N`은 응답한다. 다른 프로그램에서 써도 되는지를 밝힌 약관은 찾지 못했다(Task 12에서 배포 전 확인).

## File Structure

```
InternetDoctor.sln
src/InternetDoctor/
  InternetDoctor.csproj, app.manifest(asInvoker, PerMonitorV2), Program.cs   실행 방식 분기
  Model/Measurements.cs, Model/Report.cs, Model/Thresholds.cs
  Judging/SegmentJudge.cs, ProblemJudge.cs, ReportJudge.cs, OutcomeJudge.cs
  Probes/IProbes.cs, WindowsProbes.cs(조립), RouteProbe.cs, DownloadProbe.cs, SiteProbe.cs,
         DnsProbe.cs, DnsPacket.cs, PcStateProbe.cs, WifiProbe.cs, ManagedPcProbe.cs, AppUsageProbe.cs
  Scanning/ScanRunner.cs
  Fixing/FixOp.cs, ISettings.cs, WindowsSettings.cs, UndoStore.cs, FixRunner.cs,
         ElevatedHost.cs(권한 쪽), ElevatedClient.cs(일반 쪽)
  Ui/Copy.cs(모든 문구), ReportText.cs(결과 복사), MainViewModel.cs, MainWindow.xaml, Views/*.xaml, Theme.xaml
tests/InternetDoctor.Tests/   위 구조를 따름, Fakes.cs(정상 PC 기준값)
docs/friends-guide.md         친구용 안내문
docs/acceptance.md            실제 PC 확인표
```

---

### Task 1: 프로젝트와 측정 모델

**Files:** Create: 솔루션, 두 csproj, `app.manifest`, `Program.cs`, `Model/*.cs`, `tests/.../Fakes.cs`, `tests/.../PingStatsTests.cs`, `.gitignore`(`bin/ obj/ .superpowers/`)

**Interfaces — Produces:**

```csharp
record PingStats(int Sent, int Received, double? MedianMs) { int Lost; static PingStats From(IReadOnlyList<double?> samples); }
record DnsConfig(IReadOnlyList<string> V4, IReadOnlyList<string> V6, bool V4Manual, bool V6Manual, bool Encrypted);
record AdapterInfo(string Id, string Description, bool IsWifi, double LinkMbps, bool SupportsGigabit, string? Gateway, DnsConfig Dns);
record ProxyInfo(bool Enabled, string Server, bool? Reachable, bool ByPolicy);
record AutoTuningInfo(string Level, bool ByPolicy);             // "disabled" "highlyrestricted" "restricted" "normal" "unknown"
record UpdateSharing(double? UploadMbps, int? Mode, bool ByPolicy);
record WifiInfo(int? SignalPercent, bool? Is24GHz, bool AccessDenied);
record PcState(AdapterInfo? Adapter, bool IsLaptop, bool IsManaged, bool IsMetered, bool VpnActive,
               ProxyInfo Proxy, AutoTuningInfo AutoTuning, UpdateSharing Sharing, double UsageMbps, WifiInfo? Wifi);
record PathMeasure(PingStats Gateway, PingStats? IspHop, bool HopsAmbiguous, PingStats Anchor, bool Online);
record DnsServerResult(string Key, int Asked, int Answered, double? MedianMs);   // Key: "current" "cloudflare" "google" "kt"
record DnsMeasure(DnsServerResult Current, IReadOnlyList<DnsServerResult> Candidates);
record SiteMeasure(string Host, double? ConnectMs);
record Measurements(PcState Pc, PathMeasure Path, DnsMeasure Dns, double? DownloadMbps, IReadOnlyList<SiteMeasure> Sites);

enum Segment { PcRouter, RouterIsp, IspSite }
enum SegmentStatus { Normal, Slow, Unknown, Broken }
enum ProblemId { Dns, Proxy, AutoTuning, UpdateSharing, AppUsage, Vpn, Wifi, Cable, SlowSegment }
enum Overall { Healthy, Problems, Offline }
record Problem(ProblemId Id, bool CanFix, bool CheckedByDefault, string? Detail);  // Dns의 Detail은 후보 Key
record Report(Overall Overall, IReadOnlyDictionary<Segment, SegmentStatus> Segments, IReadOnlyList<Problem> Problems,
              string? SlowSite, Measurements Data,
              IReadOnlyList<double?> Downloads, DateTime TakenAt);   // Downloads: 검사 중 잰 다운로드 1~2회
static class Thresholds  // 아래 상수만 담는다
```

`Thresholds` 값: `GatewayWiredMs=5`, `GatewayWifiMs=20`, `IspExtraMs=30`, `LossCount=2`, `PingCount=50`, `MinDownloadMbps=10`, `EnoughLinkMbps=50`, `SiteMs=300`, `SlowSiteCount=2`, `DnsMs=50`, `DnsRatio=0.5`, `DnsGainMs=30`, `DnsDeadRatio=0.5`, `UploadMbps=1`, `UsageMbps=5`, `WifiSignal=50`, `CableMbps=100`.

`Fakes.HealthyWired()`, `Fakes.HealthyWifi()`: 모든 기준을 여유 있게 통과하는 `Measurements`(게이트웨이 1ms/4ms, 통신사 6ms, DNS 10ms, 다운로드 200Mbps, 사이트 4곳 20ms, 링크 1000/400Mbps, 공유 업로드 0, 사용량 0.1). 이후 테스트는 `with`로 한 값만 바꾼다.

- [ ] **Step 1:** `dotnet --list-sdks`에 10.x가 없으면 사용자에게 설치 허락을 받고 `winget install Microsoft.DotNet.SDK.10` 실행. Expected: 새 셸에서 `10.` 버전 표시
- [ ] **Step 2:** 저장소가 아니면 `git init`. 두 프로젝트 생성: `net48`, `UseWPF=true`, `Nullable=enable`, `PlatformTarget=x64`, exe 프로젝트에 `InternalsVisibleTo("InternetDoctor.Tests")`. `record`용 `IsExternalInit` 정의를 직접 넣는다.
- [ ] **Step 3: 실패하는 테스트**

```csharp
[Fact] void Median_ignores_lost() { var s = PingStats.From(new double?[]{1,null,3,2}); Assert.Equal(4,s.Sent); Assert.Equal(3,s.Received); Assert.Equal(2,s.MedianMs); }
[Fact] void All_lost_has_no_median() => Assert.Null(PingStats.From(new double?[]{null,null}).MedianMs);
[Fact] void Even_count_averages_middle() => Assert.Equal(2.5, PingStats.From(new double?[]{1,2,3,4}).MedianMs);
```

- [ ] **Step 4:** `dotnet test` → FAIL(형식 없음). 모델을 구현하고 다시 실행 → PASS
- [ ] **Step 5:** 설계서, 시안, 계획서도 함께 커밋: `feat: project skeleton and measurement model`

### Task 2: 구간 판정

**Files:** Create: `Judging/SegmentJudge.cs`, `SegmentJudgeTests.cs`

**Interfaces — Produces:** `record SegmentResult(IReadOnlyDictionary<Segment,SegmentStatus> Status, string? SlowSite, bool DownloadWasReason)`, `static SegmentResult SegmentJudge.Judge(Measurements m)`

규칙(위에서부터 적용):
- 어댑터나 게이트웨이가 없으면 PcRouter `Broken`, 나머지 `Unknown`. `Online=false`이고 게이트웨이가 응답하면 RouterIsp `Broken`, IspSite `Unknown`. `Online=false`이고 게이트웨이가 무응답이면 PcRouter `Broken`, 나머지 `Unknown`.
- 전부 무응답이면 그 구간 `Unknown`. 단 RouterIsp는 통신사 장비가 무응답이어도 다운로드가 10Mbps 이상이면 `Normal`.
- 손실은 `Lost ≥ 2`이고 뒤쪽 측정(게이트웨이면 IspHop 또는 Anchor, IspHop이면 Anchor)도 `Lost ≥ 2`이며 뒤쪽 손실률이 해당 손실률의 절반 이상일 때만 인정. 뒤쪽이 전부 무응답이면 근거로 쓰지 않는다.
- PcRouter가 `Slow`면 손실과 다운로드로는 RouterIsp를 `Slow`로 만들지 않고 `Unknown`으로 둔다. 지연은 게이트웨이와의 차이로 판단한다.
- 다운로드 근거는 링크 ≥ 50Mbps이고 PcRouter가 `Normal`이며 문제 3~7번이 없을 때만 쓴다. 조건이 안 맞는데 다운로드가 10Mbps 미만이면 `Unknown`.
- `HopsAmbiguous`나 `VpnActive`이면 RouterIsp, IspSite의 `Slow`를 `Unknown`으로 바꾼다. `Normal`은 그대로 둔다.
- IspSite는 앞 구간이 `Slow`면 통신사 장비 중앙값을 뺀 값이 여전히 300ms를 넘는 곳이 2곳 이상일 때 `Slow`, 빼기 전에만 넘으면 `Unknown`. 연결 실패(null)도 느린 곳으로 세되 4곳 모두 실패면 `Unknown`. 정확히 1곳이면 `Normal`과 `SlowSite`.

- [ ] **Step 1: 실패하는 테스트.** `Fakes`에서 한 값씩 바꾸는 `[Theory]` 또는 `[Fact]`:

| 이름 | 바꾼 값 | 기대(PcRouter, RouterIsp, IspSite) |
|---|---|---|
| `Healthy` | 없음 | Normal, Normal, Normal |
| `Wifi_latency_20_is_ok_21_is_slow` | 와이파이 게이트웨이 20 / 21 | Normal / Slow |
| `Wired_latency_6_is_slow` | 유선 게이트웨이 6 | Slow |
| `Loss_only_at_router_is_normal` | 게이트웨이 손실 10, 뒤쪽 0 | Normal |
| `Loss_seen_downstream_is_slow` | 게이트웨이 10, 통신사·앵커 10 | Slow, Unknown |
| `Silent_router_but_online` | 게이트웨이 0회 응답 | Unknown, Normal, Normal |
| `Isp_extra_31_is_slow` | 통신사 = 게이트웨이 + 31 | Normal, Slow |
| `Download_9_is_slow` | 다운로드 9 | Normal, Slow, `DownloadWasReason` |
| `Download_9_with_app_usage` | 다운로드 9, 사용량 6 | Normal, Unknown |
| `Download_9_on_slow_link` | 다운로드 9, 링크 20 | Normal, Unknown |
| `Download_null` | null | Normal, Normal, Normal |
| `Ambiguous_slow_becomes_unknown` | 통신사 +31, `HopsAmbiguous` | RouterIsp Unknown |
| `Ambiguous_fast_stays_normal` | `HopsAmbiguous`만 | RouterIsp Normal |
| `Two_slow_sites` / `One_slow_site` | 301ms 2곳 / 1곳 | Slow / Normal + `SlowSite` |
| `No_gateway` | Gateway null | Broken, Unknown, Unknown |
| `Offline_behind_router` | `Online=false` | Normal, Broken, Unknown |

- [ ] **Step 2:** `dotnet test --filter SegmentJudge` → FAIL. 구현 후 → PASS
- [ ] **Step 3:** 커밋 `feat: judge which segment is slow`

### Task 3: 문제 판정과 결과 확정

**Files:** Create: `Judging/ProblemJudge.cs`, `Judging/ReportJudge.cs`, 각 테스트

**Interfaces — Consumes:** Task 2 `SegmentJudge.Judge`. **Produces:**
`static IReadOnlyList<Problem> ProblemJudge.Judge(Measurements m, SegmentResult s)`,
`static Report ReportJudge.Build(Measurements m, DateTime at)`,
`static Report ReportJudge.Confirm(Report first, Report second)`

규칙: 설계서 4절 표와 항목별 규칙. 추가 결정:
- `CanFix`는 Dns, Proxy, AutoTuning, UpdateSharing만 true. `IsManaged`이거나 해당 항목이 `ByPolicy`면 false. 업데이트 공유는 지금 모드가 1~3일 때만 true(다른 모드는 되돌릴 수 없다).
- DNS 후보는 응답률이 절반을 넘은 것 중 가장 빠른 것. 현재 서버가 절반 이상 무응답이면 "응답하지 않음". VPN이나 암호화 DNS를 쓰면 `CanFix=false`. 직접 지정한 DNS는 느리면 `CanFix=false`, 응답하지 않으면 `CanFix=true, CheckedByDefault=false`. 노트북은 항상 `CheckedByDefault=false`.
- `Overall.Offline`: 구간 중 `Broken`이 있거나, DNS가 응답하지 않거나, 죽은 프록시가 있을 때. 그 밖에 문제나 `Slow`가 있으면 `Problems`, 아니면 `Healthy`(`Unknown`만 있어도 `Healthy`).
- `Confirm`: 구간은 두 번 모두 `Slow`일 때만 `Slow`, 한 번만이면 두 번째 값(두 번째만 `Slow`면 `Normal`). 문제는 두 번 모두 나온 것만 남기고 값은 두 번째 것을 쓴다. `Downloads`는 실제로 잰 값만 순서대로 잇는다. `Overall`은 다시 계산한다.

- [ ] **Step 1: 실패하는 테스트.** 문제 9가지마다 기준 바로 아래(없음)와 바로 위(있음) 한 쌍, 그리고:

```csharp
Dns_80ms_vs_candidate_45ms_is_not_a_problem      // 절반 이하가 아님
Dns_55ms_vs_candidate_20ms_picks_fastest          // Detail == "cloudflare"
Dns_manual_slow_is_guide_only                     // CanFix false
Dns_manual_dead_is_fixable_unchecked              // CanFix true, CheckedByDefault false, Overall Offline
Dns_on_laptop_is_unchecked
Proxy_reachable_but_slow_is_not_fixable           // Reachable true → Problems에 Proxy 없음
Dead_proxy_is_offline_with_fix
Sharing_enabled_without_upload_is_no_problem      // Mode 1, UploadMbps 0
Sharing_upload_unknown_is_no_problem              // UploadMbps null
Managed_pc_never_offers_fix                       // 모든 Problem.CanFix false
Vpn_with_fast_internet_is_no_problem
Wifi_access_denied_is_no_problem
Healthy_pc_has_no_problems_and_is_Healthy
Confirm_drops_problem_seen_once
Confirm_keeps_slow_only_if_seen_twice
```

- [ ] **Step 2:** `dotnet test --filter "ProblemJudge|ReportJudge"` → FAIL. 구현 후 → PASS
- [ ] **Step 3:** 커밋 `feat: judge problems and confirm by re-measuring`

### Task 4: 네트워크 측정

**Files:** Create: `Probes/IProbes.cs`, `RouteProbe.cs`, `DownloadProbe.cs`, `SiteProbe.cs`, `DnsPacket.cs`, `DnsProbe.cs`, 각 테스트

**Interfaces — Produces:**

```csharp
interface IProbes {
  Task<PcState> ReadPcAsync(CancellationToken ct);
  Task<PathMeasure> MeasurePathAsync(PcState pc, CancellationToken ct);
  Task<DnsMeasure> MeasureDnsAsync(PcState pc, CancellationToken ct);
  Task<IReadOnlyList<SiteMeasure>> MeasureSitesAsync(CancellationToken ct);
  Task<double?> MeasureDownloadAsync(CancellationToken ct);
}
static (string? Address, bool Ambiguous) RouteProbe.PickIspHop(string gateway, IReadOnlyList<string?> hops);
static double? DownloadProbe.Interpret(int status, string? contentType, long bytes, TimeSpan elapsed);
static byte[] DnsPacket.BuildQuery(ushort id, string host);
static bool DnsPacket.IsAnswer(byte[] reply, ushort id);
static class DnsCandidates { record Candidate(string Key, string[] V4, string[] V6); static IReadOnlyList<Candidate> All; }
```

정한 값:
- 경로: `Ping`에 TTL 2~8, 시간 제한 1초. 게이트웨이·통신사 장비·`1.1.1.1`(앵커)에 100ms 간격으로 50회씩 동시에 보낸다. 통신사 장비는 게이트웨이 다음에 처음 나오는 사설(10/8, 172.16/12, 192.168/16)이 아닌 주소이고 `100.64/10`은 통신사로 본다. 그 앞에 사설 주소가 있으면 `Ambiguous=true`.
- `Online`: `1.1.1.1:443`, `8.8.8.8:443` 중 하나라도 TCP 연결(2초)이 되면 true.
- 다운로드: `https://speed.cloudflare.com/__down?bytes=50000000`, 프록시 사용 안 함, 4초에 중단하고 받은 만큼으로 계산. 상태 200이고 `application/octet-stream`이 아니면 null.
- 사이트: `www.naver.com`, `www.daum.net`, `www.google.com`, `www.microsoft.com`의 443 TCP 연결 3회 중앙값, 시간 제한 2초. 이름 풀이 시간은 뺀다. 지금 DNS가 실패하면 후보 DNS로 주소를 얻는다.
- DNS: UDP 53으로 A 레코드 10개(사이트 4곳, `www.youtube.com`, `www.kakaocorp.com`, `github.com`, `www.wikipedia.org`, `www.apple.com`, `www.amazon.com`), 시간 제한 1초. 첫 번째 서버 주소에 직접 묻는다.
- 후보: cloudflare `1.1.1.1, 1.0.0.1` / `2606:4700:4700::1111, 2606:4700:4700::1001`, google `8.8.8.8, 8.8.4.4` / `2001:4860:4860::8888, 2001:4860:4860::8844`, kt `168.126.63.1, 168.126.63.2` / 없음. PC가 IPv6 DNS를 쓰면 IPv6 주소가 없는 후보는 뺀다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
PickIspHop("192.168.0.1", ["121.1.1.1"])                    == ("121.1.1.1", false)
PickIspHop("192.168.0.1", ["100.64.0.1","121.1.1.1"])       == ("100.64.0.1", false)
PickIspHop("192.168.0.1", ["10.0.0.1","121.1.1.1"])         == ("121.1.1.1", true)
PickIspHop("192.168.0.1", [null, null])                     == (null, false)
Interpret(200,"application/octet-stream",12_500_000,1s)     == 100.0
Interpret(200,"text/html",5_000,1s)                         == null   // 공용 와이파이 로그인 페이지
Interpret(302 / 403 / 429, ...)                             == null
Interpret(200,"application/octet-stream",0,4s)              == null
IsAnswer: 같은 id의 응답 true, 다른 id false, 12바이트 미만 false, RCODE=SERVFAIL false, NXDOMAIN true
```

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** 실제 연결로 한 번 확인하는 테스트에 `[Trait("Category","Live")]`를 붙이고 `dotnet test --filter Category=Live` 실행. Expected: 게이트웨이 응답이 있거나 전부 무응답, 다운로드 > 0, DNS 응답 10/10에 가까움. 평소 실행은 `--filter Category!=Live`
- [ ] **Step 4:** 커밋 `feat: network probes`

### Task 5: PC 상태 읽기

**Files:** Create: `Probes/PcStateProbe.cs`, `WifiProbe.cs`, `ManagedPcProbe.cs`, `WindowsProbes.cs`(`IProbes` 구현), 테스트

**Interfaces — Produces:** `class WindowsProbes : IProbes`, `static bool PcStateProbe.IsVpn(int ifType, bool isHardware, string description)`, `static bool WifiProbe.Is24GHz(uint centerFrequencyKhz)`, `static (string host,int port)? PcStateProbe.ParseProxy(string proxyServer)`

정한 값:
- 사용 어댑터: `GetBestInterface(1.1.1.1)`. 이것이 VPN이면 `VpnActive=true`로 하고 `Adapter`는 게이트웨이가 있는 물리 어댑터로 잡는다. VPN 판정: ifType 23(PPP)·131(tunnel), 또는 하드웨어가 아니고 설명이 `Hyper-V Virtual Ethernet`으로 시작하지 않음.
- 직접 지정한 DNS: `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{guid}`(IPv6는 `Tcpip6`)의 `NameServer`나 `ProfileNameServer`가 비어 있지 않음(뒤의 것은 네트워크 프로필마다 정한 것이라 안내만 한다). 암호화 DNS: `Dnscache\InterfaceSpecificParameters\{guid}\DohInterfaceSettings` 아래 하위 키 존재.
- IPv6 DNS를 쓰는지 볼 때 윈도우 기본값인 `fec0:0:0:ffff::1~3`은 없는 것으로 친다.
- 프록시: `HKCU\...\Internet Settings`의 `ProxyEnable`, `ProxyServer`. `http=...;https=...` 형식은 https를 우선한다. TCP 연결 2초로 `Reachable`. 정책: `HKLM`·`HKCU` `Software\Policies\...\Internet Settings`에 같은 값이 있음.
- 자동 조정, 업데이트 공유, 1Gbps 지원: "확인해 둔 사실"의 CIM 클래스를 `System.Management`로 읽는다. 실패하면 `"unknown"`, `null`, `false`. 공유 정책: `HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization`에 `DODownloadMode`가 있음.
- 사용량과 공유 업로드: 같은 5초 동안의 증가량. 사용량은 어댑터의 송수신 합, 업로드는 `BytesToLanPeers+BytesToInternetPeers+BytesToGroupPeers+BytesToLinkLocalPeers` 합.
- 와이파이: `wlanapi.dll`. 신호는 `wlanSignalQuality`, 대역은 연결된 BSSID의 `ulChCenterFrequency`. 오류 5면 `AccessDenied=true`이고 값은 null.
- 노트북: `SystemInformation.PowerStatus.BatteryChargeStatus`가 `NoSystemBattery`도 `Unknown`도 아님. 데이터 통신: `INetworkCostManager.GetCost`가 fixed 또는 variable. 관리 PC: 도메인 가입, `NetGetAadJoinInformation`의 장치 가입, `IsDeviceRegisteredWithManagement` 중 하나. 개인 PC에 회사 계정만 추가한 경우는 관리 PC가 아니다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
IsVpn(6, false, "Hyper-V Virtual Ethernet Adapter") == false
IsVpn(6, true,  "Realtek PCIe GbE") == false
IsVpn(53, false, "WireGuard Tunnel") == true
IsVpn(23, false, "WAN Miniport (PPTP)") == true
Is24GHz(2_437_000) == true;  Is24GHz(5_180_000) == false;  Is24GHz(5_975_000) == false
ParseProxy("127.0.0.1:8080") == ("127.0.0.1",8080)
ParseProxy("http=a:80;https=b:443") == ("b",443)
ParseProxy("") == null
```

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** `Live` 테스트로 이 PC의 `ReadPcAsync`를 출력해 작업 관리자·설정 앱 값과 비교. Expected: 유선 1000Mbps, `AutoTuning.Level=="normal"`, 예외 없음
- [ ] **Step 4:** 커밋 `feat: read pc network state`

### Task 6: 검사 진행

**Files:** Create: `Scanning/ScanRunner.cs`, `ScanRunnerTests.cs`

**Interfaces — Consumes:** `IProbes`, `ReportJudge`. **Produces:**

```csharp
enum ScanStage { Pc, Path, Dns, Sites, Download, Recheck }
class ScanRunner { ScanRunner(IProbes probes, Func<DateTime> now);
  Task<Report> RunAsync(Func<Task<bool>> confirmMeteredDownload, IProgress<ScanStage> progress, CancellationToken ct); }
```

순서: Pc → Path → Dns → Sites → Download, 하나씩 차례로. `Slow`나 문제가 있을 때만 Recheck: 관련된 측정만 다시 하고 `Confirm`. 이때 다시 재지 않은 값은 첫 번째 것을 그대로 쓴다. 다운로드는 `DownloadWasReason`이거나 AutoTuning 문제가 있을 때만 다시 잰다. 오프라인이면 Download를 건너뛴다. 측정 하나가 예외를 내면 그 값은 무응답/null로 처리하고 계속하며, `OperationCanceledException`만 밖으로 던진다.

- [ ] **Step 1: 실패하는 테스트** (`FakeProbes`가 호출 순서와 횟수를 기록)

```csharp
Healthy_pc_measures_everything_once
Slow_once_then_normal_reports_healthy
Slow_twice_reports_slow
Download_runs_at_most_twice
Download_never_overlaps_other_probes
Metered_and_declined_skips_download               // DownloadMbps null, Overall Healthy
Offline_skips_download
Probe_exception_does_not_abort_scan
Cancel_throws_OperationCanceled
```

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** 커밋 `feat: scan runner with re-check`

### Task 7: 변경 작업과 되돌리기 저장

**Files:** Create: `Fixing/FixOp.cs`, `ISettings.cs`, `UndoStore.cs`, `WindowsSettings.cs`, 테스트

**Interfaces — Produces:**

```csharp
abstract record FixOp { string Encode(); static FixOp? TryParse(string text); bool NeedsAdmin; }
record SetDnsCandidate(string AdapterId, string Key) : FixOp;       // dns|{guid}|cloudflare
record RestoreDns(string AdapterId, string[]? V4, string[]? V6) : FixOp; // dnsset|{guid}|dhcp|2001:..,2001:..   null = 자동
record SetAutoTuning(string Level) : FixOp;                         // autotuning|normal
record SetUpdateSharing(int Mode) : FixOp;                          // sharing|0
record SetProxyEnabled(bool Enabled) : FixOp;                       // proxy|0, NeedsAdmin=false
interface ISettings { bool AdapterExists(string id); DnsConfig ReadDns(string id); string ReadAutoTuning(); int? ReadSharingMode();
                      bool ReadProxyEnabled(); void Apply(FixOp op); Task<bool> IsOnlineAsync(); }
record UndoEntry(ProblemId Id, string RestoreOp, string AppliedOp, DateTime At);
class UndoStore { UndoStore(string folder); UndoLoad Load(); void Save(IReadOnlyList<UndoEntry> entries); }
record UndoLoad(IReadOnlyList<UndoEntry> Entries, bool Damaged);
enum UndoCheck { Ready, ChangedElsewhere, AdapterMissing }
static UndoCheck UndoStore.Check(UndoEntry e, ISettings s);
```

정한 값:
- `TryParse`는 GUID, 후보 Key, `IPAddress.TryParse`, 자동 조정 4단계, 모드 0~3만 통과시키고 나머지는 null.
- 적용: DNS는 `netsh interface ipv4|ipv6 set dnsservers` / `add dnsservers`(인터페이스 번호 지정, `validate=no`), 자동 복구는 `source=dhcp`. 자동 조정은 `netsh int tcp set global autotuninglevel=`. 공유는 CIM `SetDownloadMode`. 프록시는 레지스트리 후 `InternetSetOption` 39, 37. `netsh.exe`는 `System32` 전체 경로로, 창 없이 실행하고 종료 코드가 0이 아니면 예외. `Apply`는 적용 후 다시 읽어 값이 다르면 예외.
- `SetDnsCandidate`는 IPv4를 바꾸고, 그 어댑터가 IPv6 DNS를 쓰고 있을 때만 IPv6도 바꾼다.
- `undo.json`은 임시 파일에 쓴 뒤 `File.Replace`(없으면 `File.Move`). 같은 항목을 다시 고치면 처음 저장한 원래 값을 유지한다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
Every_op_round_trips_through_Encode_and_TryParse
TryParse_rejects("dns|not-a-guid|cloudflare", "dns|{guid}|evil", "dnsset|{guid}|1.1.1.1 & calc|dhcp", "autotuning|foo", "sharing|9", "rm|x", "")
Undo_survives_reload
Second_fix_keeps_first_original
Damaged_file_loads_as_Damaged_and_is_not_deleted
Check_is_ChangedElsewhere_when_current_value_is_not_ours
Check_is_AdapterMissing_when_adapter_gone
```

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS. `WindowsSettings.Apply`는 실행하지 않고 읽기 함수만 `Live`로 확인한다(적용은 Task 12)
- [ ] **Step 3:** 커밋 `feat: fix operations and undo store`

### Task 8: 관리자 권한 실행

**Files:** Create: `Fixing/ElevatedHost.cs`, `ElevatedClient.cs`, `Probes/AppUsageProbe.cs`, Modify: `Program.cs`, 테스트

**Interfaces — Produces:**

```csharp
enum OpStatus { Applied, Failed, RolledBack }
record OpResult(string Op, OpStatus Status, string? Error);
record AppUsage(string Name, double Mbps);
interface IElevated { Task<ElevatedReply> RunAsync(IReadOnlyList<string> ops, bool wasOnline, CancellationToken ct); }
record ElevatedReply(bool Declined, IReadOnlyList<OpResult> Results, IReadOnlyList<AppUsage>? Apps);
static Task<IReadOnlyList<OpResult>> ElevatedHost.ExecuteAsync(IReadOnlyList<string> ops, bool wasOnline, ISettings s);
```

정한 값:
- 실행: `InternetDoctor.exe --elevated <pipe guid> <online 0|1> <op>...`, `Verb=runas`. 오류 1223이면 `Declined=true`.
- 파이프는 일반 쪽이 서버다. 접근 권한은 현재 사용자와 Administrators 그룹만. 관리자 계정이 따로 있어도 연결되어야 한다. 60초 안에 응답이 없으면 모든 작업을 `Failed`로 본다.
- `ExecuteAsync`: 하나라도 `TryParse`가 null이거나 `NeedsAdmin=false`면 아무것도 실행하지 않고 전부 `Failed`. 작업 하나가 실패해도 나머지는 계속한다. 끝난 뒤 `wasOnline`인데 `IsOnlineAsync()`가 3초 간격 3회 모두 false면 적용한 것을 역순으로 되돌리고 `RolledBack`. 되돌리기까지 이 안에서 하므로 권한 창이 또 뜨지 않는다.
- `app-usage` 작업: `SetPerTcpConnectionEStats`(IPv4·IPv6)로 5초간 프로세스별 합을 재어 상위 3개. 합이 전체 사용량의 절반 미만이면(UDP를 쓰는 앱) 빈 목록으로 하고 화면에는 "어떤 앱인지 확인할 수 없어요. 작업 관리자의 네트워크 열을 확인해 보세요"라고 표시한다.

- [ ] **Step 1: 실패하는 테스트** (`FakeSettings` 사용)

```csharp
Invalid_op_runs_nothing
Proxy_op_is_rejected_in_elevated_process
One_failure_does_not_stop_others
Rolls_back_in_reverse_when_connection_lost
No_rollback_when_it_was_offline_before
```

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** 사용자에게 알리고 `app-usage`만으로 실제 권한 창을 시험(설정 변경 없음). 승인하면 목록, 거절하면 `Declined`. 커밋 `feat: elevated helper`

### Task 9: 고치기, 전후 비교, 되돌리기

**Files:** Create: `Judging/OutcomeJudge.cs`, `Fixing/FixRunner.cs`, 테스트

**Interfaces — Consumes:** Task 3 `Report`, Task 4 `IProbes`, Task 7, Task 8. **Produces:**

```csharp
enum Outcome { Improved, NoChange, ChangedUnmeasured, Failed, RolledBack }
record FixResult(ProblemId Id, Outcome Outcome, string? Before, string? After);
static Outcome OutcomeJudge.Dns(DnsServerResult before, DnsServerResult after);
static Outcome OutcomeJudge.Download(IReadOnlyList<double?> before, IReadOnlyList<double?> after);
class FixRunner { Task<FixRun> FixAsync(Report report, IReadOnlyList<ProblemId> chosen, CancellationToken ct);
                  Task<FixRun> UndoAsync(CancellationToken ct); }
record FixRun(bool Declined, bool UndoSaveFailed, bool StillOffline, IReadOnlyList<FixResult> Results, IReadOnlyList<(ProblemId, UndoCheck)> Skipped);
```

순서: 원래 값 읽기 → `undo.json` 저장(실패하면 중단) → 프록시 변경 → 권한 작업 → 적용되지 않은 항목은 `undo.json`에서 제거 → 관련 항목만 재측정. 프록시를 바꾼 뒤 되던 연결이 끊기면 여기서 되돌린다. 되돌리기가 성공한 항목만 파일에서 지운다.

결과 기준은 설계서 7절 6번. AutoTuning은 `Report.Downloads` 2회와 고친 뒤 2회의 평균을 비교하고, 값이 하나라도 null이면 `ChangedUnmeasured`. UpdateSharing은 항상 `ChangedUnmeasured`. Proxy는 시스템 설정을 따르는 웹 요청이 성공하면 `Improved`.

- [ ] **Step 1: 실패하는 테스트**

```csharp
Dns(100→69) Improved; Dns(100→71) NoChange; Dns(60→41) NoChange /*19ms*/; Dns(응답없음→20) Improved
Download([100,100]→[121,121]) Improved; →[119,119] NoChange; →[null,120] ChangedUnmeasured
Only_chosen_problems_are_applied
Guide_only_problem_is_never_applied_even_if_chosen
Undo_is_saved_before_first_change
Save_failure_changes_nothing
Declined_prompt_changes_nothing_and_leaves_no_undo      // 프록시도 함께 골랐을 때 포함
Failed_op_is_removed_from_undo
Undo_skips_ChangedElsewhere_and_keeps_entry
Undo_without_admin_ops_shows_no_prompt                  // 프록시만 되돌릴 때 IElevated 호출 0회
```

(`Declined_prompt...` 때문에 권한 작업이 있으면 프록시는 권한 승인 뒤에 바꾼다.)

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** 커밋 `feat: fix, compare and undo`

### Task 10: 화면

**Files:** Create: `Ui/*`, `MainViewModelTests.cs`, `CopyTests.cs`, Modify: `Program.cs`

**Interfaces — Produces:** `class MainViewModel { Screen Screen; ICommand Scan, Cancel, Fix, Undo, ShowDetails, CopyResult, FindApp; bool IsBusy; bool CanClose; }`, `enum Screen { Start, Scanning, Result, Fixing, AfterFix, Details }`, `static string Copy.Headline(Report r)`

정한 값:
- 창 520×680, 최소 460×560, 크기 조절 가능. 글꼴 `Segoe UI Variable Text, Segoe UI, Malgun Gothic`. 색: 강조 `#0b6b63`, 느림 `#b3420f`, 느림 배경 `#fcece3`, 글자 `#17252b`, 보조 글자 `#54666e`, 선 `#d9e1e4`. 배치는 시안 A.
- 구간 선: 정상은 얇은 실선+"정상", 느림은 굵은 줄무늬+"느림", 끊김은 가운데가 끊긴 선+"끊김", 모름은 회색 점선+"확인할 수 없음". 화면 읽기 프로그램용 이름도 같은 글자로 넣는다.
- 제목: 첫 번째 `Slow` 구간에 따라 "PC와 공유기 사이가 느려요" / "공유기와 통신사 사이가 느려요" / "통신사와 사이트 사이가 느려요". 구간은 정상이고 문제만 있으면 "고치면 좋을 점을 찾았어요". `Healthy`는 "정상이에요", 단 `Unknown` 구간이 있으면 "찾은 문제가 없어요". `Offline`은 죽은 DNS·프록시면 "PC 설정 때문에 인터넷이 안 돼요", 아니면 "인터넷이 끊겨 있어요".
- 시작 화면: "인터넷이 느린 곳을 찾아볼게요" / "1~2분 걸리고 데이터를 최대 100MB 써요. 검사만으로는 설정이 바뀌지 않아요." / "속도를 재려고 Cloudflare, Google, KT와 사이트 4곳에 접속합니다. 결과는 이 PC에만 저장돼요."
- 노트북 DNS 안내: "카페나 학교 와이파이에서는 로그인 화면이 안 뜰 수 있어요. 그럴 때는 되돌리기를 누르세요"
- 와이파이 권한이 없으면 '자세히'에 "와이파이 신호를 확인할 수 없음"과 `ms-settings:privacy-location`을 여는 링크.
- `IsBusy`면 모든 실행 명령이 꺼진다. Fixing 중에는 창을 닫을 수 없고 "설정을 바꾸는 중이에요. 잠시만 기다려 주세요"를 보여준다. 검사 중에 닫으면 취소하고 닫는다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
Headline 8가지 경우 각각
Friend_facing_copy_has_no_jargon       // Details 외 Copy 문구에 아래 금지어가 없음
Fix_button_hidden_when_healthy
Fix_button_disabled_when_nothing_checked
Second_Fix_click_while_busy_is_ignored
CanClose_is_false_while_fixing
Cancel_returns_to_start
Damaged_undo_shows_notice_and_app_starts
```

(문구 검사의 금지어는 `DNS`, `프록시`, `TCP`, `ms`. VPN은 친구가 앱 이름으로 알고 있어 허용한다.)

- [ ] **Step 2:** FAIL 확인 → 구현 → PASS
- [ ] **Step 3:** `--demo <이름>` 인자를 DEBUG 빌드에만 넣어 가짜 `Report`로 각 화면을 띄우고(healthy, wifi, dns, offline, proxy, unknown, afterfix), 화면을 캡처해 시안 A와 비교. 배율 100%·150%에서 글자 잘림이 없고 Tab·Space·Enter만으로 검사부터 되돌리기까지 된다
- [ ] **Step 4:** 캡처를 사용자에게 보여 의견을 받는다(결과 화면 외에는 처음 보는 화면이다). 커밋 `feat: user interface`

### Task 11: 결과 복사와 마지막 결과 저장

**Files:** Create: `Ui/ReportText.cs`, 테스트, Modify: `MainViewModel.cs`

**Interfaces — Produces:** `static string ReportText.Build(Report r)`, `last-report.txt`(같은 글, 덮어쓰기)

내용: 검사 시각, 유선/와이파이, 링크 속도, 구간별 상태와 중앙값·손실, 다운로드 속도, DNS 중앙값, 사이트 4곳 시간, 찾은 문제.

- [ ] **Step 1: 실패하는 테스트:** `Contains_time_and_all_segments`, `Unknown_values_say_확인할_수_없음`, `Never_contains_addresses_or_names`(어댑터 GUID, 게이트웨이, DNS·통신사 장비 IP, 프록시 서버 주소가 글에 없음)
- [ ] **Step 2:** FAIL 확인 → 구현 → PASS. 커밋 `feat: copyable result`

### Task 12: 배포본과 실제 확인

**Files:** Create: `docs/friends-guide.md`, `docs/acceptance.md`, `build.ps1`, `SingleFileTests.cs`

- [ ] **Step 1:** 테스트 `Exe_references_only_framework_assemblies`: exe의 참조 어셈블리가 모두 GAC에서 로드됨. `build.ps1`은 테스트 후 Release 빌드하고 `dist/InternetDoctor.exe`만 복사. Expected: `dist`에 파일 하나, 10MB 미만, 빈 폴더로 옮겨도 실행됨
- [ ] **Step 2:** `friends-guide.md` 한 쪽: 받는 법, "알 수 없는 게시자" 경고가 나올 수 있음, 스마트 앱 컨트롤이 막는 PC에서는 쓸 수 없음(끄라고 권하지 않음), 관리자 확인 창이 뜨는 때, 되돌리는 법, 접속하는 외부 서버
- [ ] **Step 3:** 속도 측정 서버의 이용 조건을 Cloudflare 약관에서 확인하고 사용자에게 결과를 알린다. 허용 여부가 분명하지 않으면 **널리 나누기 전에** 사용자가 정한다
- [ ] **Step 4:** 실제 설정 변경 확인. 가상 PC(윈도우 10, 11)가 필요하다. 이 PC에는 샌드박스와 Hyper-V가 꺼져 있으므로 준비 방법을 사용자와 먼저 정한다. 항목마다 변경 전 값 → 고친 값 → 되돌린 값을 `acceptance.md`에 적고 처음과 마지막이 같아야 한다:
  DNS(자동, 직접 지정, IPv6 포함), 프록시, 자동 조정, 업데이트 공유 / 표준 사용자 계정 + 다른 관리자 계정 / 권한 거절 / 오프라인 / VPN / 적용 직후 연결 끊김(자동 되돌리기) / 껐다 켠 뒤 되돌리기
- [ ] **Step 5:** 사용자 PC에서 검사만 실행해 정상 PC에 문제를 지어내지 않는지 5회 확인. 이후 친구 2~3명(노트북+와이파이 1명 이상)의 "결과 복사" 내용으로 `Thresholds`를 조정하고 바뀐 값을 설계서에도 적는다
- [ ] **Step 6:** 커밋 `chore: release build and guides`
