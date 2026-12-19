# 인터넷 진단

윈도우 PC에서 인터넷이 **어디에서 느린지** 찾아 주고, PC 설정 때문이면 사용자가 고른 것만 고치고 되돌려 주는 프로그램입니다. 네트워크를 잘 모르는 친구가 혼자 쓸 수 있게 만들었고, 설치 없이 exe 파일 하나로 실행됩니다.

**[다운로드와 사용 안내](https://jonghyeon09.github.io/internet-doctor/)**

C#, WPF, .NET Framework 4.8 · 윈도우 10 1903 이후(x64), 윈도우 11

> **지금 상태:** 자동 테스트와 정상 PC에서의 검사는 확인했습니다. 실제 설정을 고치고 되돌리는 동작은 아직 가상 PC에서 확인하지 않았습니다. 남은 항목은 [확인표](docs/acceptance.md)에 있습니다.

## 시작하기

윈도우와 .NET SDK가 필요합니다(10.0.405에서 확인). 명령은 저장소 폴더의 PowerShell에서 실행합니다.

테스트를 돌리고 배포 파일 `dist\InternetDoctor.exe`를 만듭니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

자동 테스트만 돌립니다. 저장소 경로가 길면 테스트를 찾지 못할 수 있어 짧은 출력 폴더를 씁니다.

```powershell
dotnet test tests\InternetDoctor.Tests -o "$env:TEMP\idt" --filter "Category!=Live"
```

`Live` 테스트는 이 PC의 설정을 읽고 실제 인터넷에 접속합니다. 설정은 바꾸지 않습니다.

```powershell
dotnet test tests\InternetDoctor.Tests -o "$env:TEMP\idt" --filter "Category=Live"
```

## 시연 모드

가짜 PC로 화면을 띄웁니다. 판정과 고치기는 진짜 코드가 하지만 측정값과 설정은 가짜라서 내 PC는 바뀌지 않습니다. Debug 빌드에만 있습니다.

```powershell
dotnet build src\InternetDoctor -c Debug
```

```powershell
.\src\InternetDoctor\bin\Debug\net48\InternetDoctor.exe --demo wifi
```

`wifi` 자리에 `healthy`, `dns`, `offline`, `undo` 등을 넣을 수 있습니다. 전체 이름은 [DemoPc.cs](src/InternetDoctor/Ui/Demo/DemoPc.cs)에 있습니다. `--demo-shots 폴더`를 쓰면 모든 화면을 PNG로 저장합니다.

## 코드 구조

검사는 `Probes → Judging → Ui` 순서로 흐르고, 사용자가 고치기를 누르면 `Fixing`이 설정을 바꿉니다.

| `src/InternetDoctor/` | 하는 일 |
|---|---|
| `Probes` | 공유기, 통신사, 사이트, DNS, 속도, PC 설정을 측정 |
| `Scanning` | 측정을 차례로 실행하고, 문제가 보이면 다시 재서 확정 |
| `Judging` | 측정값으로 느린 구간과 문제를 판정 |
| `Fixing` | 설정 변경, 되돌리기, 관리자 권한 프로세스 |
| `Model` | 측정값과 결과의 자료형, 판정 기준값(`Thresholds.cs`) |
| `Ui` | 화면, 문구(`Copy.cs`), 시연 모드 |

관리자 권한이 필요한 작업은 같은 exe를 `--elevated`로 한 번 더 띄워서 합니다.

## 바꿀 때 지킬 것

- 배포 파일은 exe 하나입니다. 별도 DLL이 필요한 패키지를 넣지 않습니다.
- 설정을 바꾸기 전에 원래 값을 저장하고, 저장하지 못하면 바꾸지 않습니다.
- 관리자 쪽은 정해진 작업과 검증한 값만 받습니다(`FixOp.TryParse`).
- 읽지 못한 값은 문제로 단정하지 않고 "확인할 수 없음"으로 둡니다.
- 검사 결과를 밖으로 보내지 않습니다.
- 전문 용어는 '자세히' 화면에만 씁니다.

## 새 버전 내기

1. `src/InternetDoctor/InternetDoctor.csproj`, `build.ps1`, `tests/InternetDoctor.Tests/SingleFileTests.cs`의 버전을 함께 올리고 `main`에 합칩니다.
2. `main`에서 `v1.0.1`처럼 버전과 같은 태그를 만들어 올립니다. GitHub가 테스트하고 빌드해서 릴리스 초안을 만듭니다.
3. 초안의 exe를 내려받아 실행해 봅니다.
4. 괜찮으면 릴리스를 공개합니다. 그때부터 다운로드 페이지의 버튼이 새 버전을 받습니다. 문제가 있으면 공개하지 않습니다.

## 문서

- [설계서](docs/superpowers/specs/2026-12-19-internet-doctor-design.md): 목적, 검사 항목과 기준, 화면
- [결정 기록](docs/decisions.md): 만들면서 정한 것과 알고 있는 문제
- [확인표](docs/acceptance.md): 실제 PC와 가상 PC에서 확인할 것
- [다운로드 페이지](https://jonghyeon09.github.io/internet-doctor/): 친구에게 알려 주는 다운로드와 사용 안내. 원본은 [site/index.html](site/index.html)
