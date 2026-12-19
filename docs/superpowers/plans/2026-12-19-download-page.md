# 다운로드 페이지 구현 계획

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 친구가 고정된 웹 주소 하나에서 최신 `InternetDoctor.exe`를 내려받게 한다.

**Architecture:** `site/index.html` 한 쪽을 GitHub Pages에 올리고, 버튼은 GitHub의 최신 릴리스 파일로 연결한다. 버전 태그를 올리면 윈도우 러너가 `build.ps1`을 실행하고, 쓰기 권한이 있는 별도 작업이 릴리스 초안을 만든다. 초안은 사람이 실행해 본 뒤 공개한다.

**Tech Stack:** 정적 HTML/CSS, GitHub Pages, GitHub Actions, PowerShell 5.1, xUnit(.NET Framework 4.8)

**Spec:** `docs/superpowers/specs/2026-12-19-download-page-design.md`

## Global Constraints

- 페이지 주소: `https://jonghyeon09.github.io/internet-doctor/`
- 다운로드 주소: `https://github.com/jonghyeon09/internet-doctor/releases/latest/download/InternetDoctor.exe`
- 페이지에는 외부 글꼴, 스크립트, 추적 코드를 쓰지 않고 `noindex`를 넣는다.
- 보호 기능을 끄라고 권하지 않는다. 망설여지면 실행하지 않아도 된다는 말을 남긴다.
- 릴리스는 항상 초안으로 만든다. 쓰기 권한은 릴리스 작업에만 주고, `github.token` 말고 다른 비밀 값은 쓰지 않는다.
- 테스트와 `build.ps1`의 검사를 빼거나 약하게 하지 않는다.
- 주석은 꼭 필요한 것만 한국어로 쓴다. 단, `.ps1`은 ASCII만 쓴다(PowerShell 5.1이 BOM 없는 파일의 한글을 잘못 읽음).
- 저장소 공개, `main` 병합, 태그 푸시, 릴리스 공개는 각각 사용자 확인을 받은 뒤에 한다.

## Review Focus

1. 휴대폰에서 링크를 엶 → 글이 잘리지 않고 윈도우 PC에서 받으라는 안내가 보인다. (Task 1)
2. 태그와 exe 버전이 다름 → 빌드 전에 멈추고 릴리스가 생기지 않는다. (Task 2)
3. 같은 태그의 작업을 다시 실행함 → 초안이 둘이 되거나 공개한 파일이 바뀌지 않고 멈춘다. (Task 2)
4. PR에서 작업이 돎 → 빌드만 하고 릴리스는 만들지 않는다. (Task 2)
5. 공개한 릴리스가 아직 없음 → 버튼이 404가 되므로, 다운로드를 확인하기 전에는 링크를 보내지 않는다. (Task 4)

## 파일

| 파일 | 하는 일 |
|---|---|
| `site/index.html` (생성) | 다운로드와 사용 안내 |
| `tests/InternetDoctor.Tests/DownloadPageTests.cs` (생성) | 페이지가 지킬 규칙 |
| `.github/scripts/check-tag.ps1` (생성) | 태그와 프로젝트 버전 비교 |
| `.github/release-notes.md` (생성) | 릴리스 글의 틀 |
| `.github/workflows/release.yml` (생성) | PR에서 빌드, 태그에서 릴리스 초안 |
| `.github/workflows/pages.yml` (생성) | `site/`를 Pages에 배포 |
| `docs/friends-guide.md` (삭제) | 내용을 페이지로 옮김 |
| `README.md`, `docs/acceptance.md`, `docs/decisions.md` (수정) | 안내문 링크와 새 버전 내는 법 |

---

### Task 1: 다운로드 페이지

**Files:** Create `site/index.html`, `tests/InternetDoctor.Tests/DownloadPageTests.cs` · Delete `docs/friends-guide.md` · Modify `README.md`, `docs/acceptance.md`, `docs/decisions.md`

**Interfaces:** Produces: `site/` 폴더. 이 폴더 전체가 공개된다(Task 3).

- [ ] **Step 1: 실패하는 테스트 작성**

`[CallerFilePath]`로 저장소의 `site/index.html`을 찾는다. 테스트는 짧은 임시 폴더에서 실행되므로 실행 위치를 기준으로 찾지 않는다.

```csharp
[Fact] public void Button_downloads_the_latest_release() =>
    Assert.Contains("href=\"https://github.com/jonghyeon09/internet-doctor/releases/latest/download/InternetDoctor.exe\"", Page);

[Fact] public void Page_loads_nothing_from_outside()
{
    Assert.DoesNotMatch(@"(?i)<(script|iframe|img|link)\b", Page);
    Assert.DoesNotMatch(@"(?i)@import|url\(", Page);
}

[Fact] public void Page_asks_not_to_be_indexed() =>
    Assert.Contains("<meta name=\"robots\" content=\"noindex\">", Page);

[Fact] public void Page_fits_a_phone_and_sends_people_to_a_windows_pc()
{
    Assert.Contains("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">", Page);
    Assert.Contains("윈도우 PC에서 이 페이지를 열어 받으세요", Page);
}

[Fact] public void Page_is_honest_about_risk()
{
    Assert.Contains("아직 시험 중이에요", Page);
    Assert.Contains("실행하지 않아도 괜찮아요", Page);
    Assert.Contains("PC를 지켜 주는 기능이니 끄지 마세요", Page);
}
```

- [ ] **Step 2: 실패 확인**

Run: `dotnet test tests\InternetDoctor.Tests -o "$env:TEMP\idt" --filter "FullyQualifiedName~DownloadPageTests"`
Expected: `site/index.html`이 없어서 5개 모두 FAIL

- [ ] **Step 3: `site/index.html` 작성**

- `lang="ko"`, 제목 "인터넷 진단", CSS는 `<style>` 안에 둔다. 글꼴은 `"Malgun Gothic", system-ui, sans-serif`.
- 색: 바탕 `#ffffff`, 글자 `#17252b`, 보조 글자 `#54666e`, 선 `#d9e1e4`, 버튼 `#0b6b63`(올렸을 때 `#08564f`). 자판 초점이 보이게 한다.
- 순서: 제목, 한 줄 설명, 버튼, 지원 환경, 시험 중 알림, 그다음 설계서의 일곱 절.
- 설명: "인터넷이 어디에서 느린지 찾아 주는 윈도우 프로그램이에요."
- 지원 환경: "윈도우 10(2019년 이후 업데이트)·11, 64비트 · 설치 없음". 그 아래 "휴대폰이라면 윈도우 PC에서 이 페이지를 열어 받으세요."
- 알림: "아직 시험 중이에요. 설정을 고치고 되돌리는 기능은 실제 PC에서 다 확인하지 못했어요."
- 본문은 `docs/friends-guide.md`의 문장을 그대로 옮기고 다음만 바꾼다.
  - 받는 법 1번: "친구가 알려 준 이 페이지에서만 `InternetDoctor.exe`를 받으세요. 다른 곳에서 찾은 파일은 쓰지 마세요."
  - 경고 절 맨 앞에 추가: "**브라우저가 다운로드를 막거나 물어볼 때**: 아직 많은 사람이 받지 않은 파일이라 나올 수 있어요. 이 페이지에서 받은 파일인지 확인하세요. 망설여지면 받지 않아도 괜찮아요."
  - "알 수 없는 게시자" 항목의 "친구에게 보낸 파일이 맞는지 먼저 물어보세요"는 "친구에게 이 페이지가 맞는지 먼저 물어보세요"로 바꾼다.

- [ ] **Step 4: 통과 확인**

Run: Step 2와 같음. Expected: 5개 PASS

- [ ] **Step 5: 눈으로 확인**

브라우저에서 375px와 1280px 너비로 연다. 가로 스크롤이 없고 버튼이 첫 화면에 있어야 한다. 원래 안내문과 나란히 보며 빠진 문단이 없는지 확인한다.

- [ ] **Step 6: 안내문을 한 곳으로 합치기**

`docs/friends-guide.md`를 지운다. `docs/acceptance.md`의 `friends-guide.md` 세 곳은 `site/index.html`로 바꾸고, "메신저로 받은 파일"은 "다운로드 페이지에서 받은 파일"로 바꾼다. `docs/decisions.md`의 "친구용 안내문에 있다"는 "다운로드 페이지에 있다"로 바꾼다. README의 문서 목록은 페이지 주소로 연결하고, 소개 아래에도 다운로드 링크를 넣는다.

Run: `git grep -n "friends-guide" -- . ":!docs/superpowers"`
Expected: 출력 없음

- [ ] **Step 7: 커밋** `feat: 다운로드 페이지 추가`

### Task 2: 태그로 릴리스 초안 만들기

**Files:** Create `.github/scripts/check-tag.ps1`, `.github/release-notes.md`, `.github/workflows/release.yml` · Modify `README.md`

**Interfaces:** Consumes: `build.ps1` → `dist\InternetDoctor.exe`. Produces: 자산 이름이 정확히 `InternetDoctor.exe`인 초안 릴리스.

- [ ] **Step 1: `check-tag.ps1 -Tag <string>` 작성**

`src\InternetDoctor\InternetDoctor.csproj`의 `<Version>`을 읽는다. `-Tag`가 `v<Version>`과 대소문자까지 같으면 종료 코드 0, 아니면 두 값을 보여 주고 1로 끝난다. ASCII만 쓴다.

- [ ] **Step 2: 세 경우 확인**

```powershell
foreach ($t in 'v1.0.0', 'v1.0.1', '1.0.0') { powershell -NoProfile -ExecutionPolicy Bypass -File .github\scripts\check-tag.ps1 -Tag $t; "$t -> $LASTEXITCODE" }
```

Expected: 차례로 `0`, `1`, `1`

- [ ] **Step 3: `.github/release-notes.md` 작성**

```markdown
[다운로드 페이지](https://jonghyeon09.github.io/internet-doctor/)의 안내를 먼저 읽어 주세요.

아직 시험 중이에요. 설정을 고치고 되돌리는 기능은 실제 PC에서 다 확인하지 못했어요. 서명이 없어서 윈도우가 경고할 수 있어요.

SHA-256: `{SHA256}`
```

- [ ] **Step 4: `.github/workflows/release.yml` 작성**

| 부분 | 정한 것 |
|---|---|
| `on` | `push.tags: ['v*']`, `pull_request`(경로: `src/**`, `tests/**`, `site/**`, `build.ps1`, `.github/workflows/release.yml`, `.github/scripts/check-tag.ps1`) |
| 최상위 `permissions` | `contents: read` |
| 작업 `build` | `windows-latest`, 30분 제한. `checkout@v7`(`persist-credentials: false`) → `setup-dotnet@v6`(`10.0.x`) → 태그일 때만 `check-tag.ps1` → `build.ps1` → `upload-artifact@v7`(이름 `exe`, `dist/InternetDoctor.exe`, 없으면 오류, 7일 보관) |
| 작업 `draft` | `needs: build`, `if: github.event_name == 'push'`, `ubuntu-latest`, `contents: write`. `checkout@v7` → `download-artifact@v8` → 아래 스크립트 |

PowerShell 단계는 `shell: powershell`(5.1)로 실행하고, 태그 이름은 `env`로 넘긴다(`${{ }}`를 스크립트 안에 직접 쓰지 않음). PR에서도 빌드하는 까닭은 화면을 쓰는 테스트가 러너에서 통과하는지 공개하기 전에 알기 위해서다.

```bash
# 초안까지 포함해 같은 태그의 릴리스가 있으면 멈춘다.
existing=$(gh api --paginate "repos/$GITHUB_REPOSITORY/releases" --jq '.[] | select(.tag_name == env.TAG) | .id')
if [ -n "$existing" ]; then echo "이미 $TAG 릴리스가 있습니다."; exit 1; fi
hash=$(sha256sum InternetDoctor.exe | cut -d' ' -f1)
sed "s/{SHA256}/$hash/" .github/release-notes.md > "$RUNNER_TEMP/notes.md"
gh release create "$TAG" InternetDoctor.exe --draft --verify-tag --title "인터넷 진단 ${TAG#v}" --notes-file "$RUNNER_TEMP/notes.md"
```

- [ ] **Step 5: 로컬 빌드 확인**

Run: `powershell -ExecutionPolicy Bypass -File .\build.ps1`
Expected: 모든 테스트 통과, `File:`, `Size:`, `SHA-256:` 출력

- [ ] **Step 6: README에 "새 버전 내기" 추가**

순서: `InternetDoctor.csproj`, `build.ps1`, `SingleFileTests.cs`의 버전을 함께 올림 → `main`에 합침 → `v버전` 태그 푸시 → 초안의 exe를 받아 실행 → 릴리스 공개. 문제가 있으면 초안을 공개하지 않는다고 적는다.

- [ ] **Step 7: 커밋** `ci: 태그로 릴리스 초안 만들기`

### Task 3: Pages 배포

**Files:** Create `.github/workflows/pages.yml`

**Interfaces:** Consumes: Task 1의 `site/`

- [ ] **Step 1: 워크플로 작성**

`on`: `main` 푸시(경로 `site/**`, `.github/workflows/pages.yml`)와 `workflow_dispatch`. 권한: `contents: read`, `pages: write`, `id-token: write`. `concurrency`: 그룹 `pages`, 진행 중인 배포는 취소하지 않음. 환경: `github-pages`, 주소는 배포 단계의 `page_url`. 단계: `checkout@v7` → `upload-pages-artifact@v5`(`path: site`) → `deploy-pages@v5`.

- [ ] **Step 2: 커밋** `ci: 다운로드 페이지를 Pages에 배포`

- [ ] **Step 3: 브랜치를 푸시하고 PR을 열어 러너에서 확인**

Expected: `build` 작업 통과, `draft`는 건너뜀. 첫 실행이 YAML 문법 검사도 겸한다.

`build`가 실패하면 superpowers:systematic-debugging으로 원인을 찾는다. 테스트를 빼지 않는다. 쉽게 고칠 수 없으면 멈추고, 설계서의 대안(개발 PC에서 빌드해 초안에 올리기)으로 바꿀지 사용자에게 알린다.

### Task 4: 공개하고 확인하기

이 세션에서 사용자와 함께 한다. 서브에이전트에게 맡기지 않는다.

- [ ] **Step 1: 비밀 값 검사.** 모든 브랜치의 이력에서 키, 토큰, 비밀번호, 개인 폴더 경로를 찾는다. 지난 PR의 글과 댓글, Actions 로그도 본다. Expected: 커밋 이메일 말고는 없음. 있으면 공개하지 않고 알린다.
- [ ] **Step 2: 사용자 확인 후 저장소 공개.** `gh repo edit jonghyeon09/internet-doctor --visibility public --accept-visibility-change-consequences`
- [ ] **Step 3: Pages 켜기.** `gh api -X POST repos/jonghyeon09/internet-doctor/pages -f build_type=workflow`
- [ ] **Step 4: 사용자 확인 후 PR 병합.** Expected: `pages.yml` 통과, 페이지 주소가 200
- [ ] **Step 5: 사용자 확인 후 `main`에 `v1.0.0` 태그 푸시.** Expected: 초안 하나, 자산 `InternetDoctor.exe` 하나, 본문에 SHA-256
- [ ] **Step 6: 초안 확인.** 사용자가 초안의 exe를 실행해 '검사 시작'이 되는지 본다. 고치기는 누르지 않는다.
- [ ] **Step 7: 사용자 확인 후 릴리스 공개.** `gh release edit v1.0.0 --draft=false --latest`
- [ ] **Step 8: 로그인하지 않은 상태로 다운로드 확인**

```bash
curl -fsSL -o "<스크래치 폴더>/InternetDoctor.exe" https://github.com/jonghyeon09/internet-doctor/releases/latest/download/InternetDoctor.exe
sha256sum "<스크래치 폴더>/InternetDoctor.exe"
```

Expected: 릴리스 글의 SHA-256과 같음. 페이지의 버튼도 로그인하지 않은 브라우저에서 눌러 본다. 그다음 친구에게 링크를 보내도 된다고 알린다.
