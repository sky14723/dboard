# DBoard

Windows 수업용 키보드 판서 · 터치 판서 · USB 실물화상기 앱.

## Preview와 같은 기반

기준: sky14723/Preview, commit 67d2774591d6f62391a8d62e63f20d10998028a0bc6c7c27be60c5a3903811d9.

- C# / .NET 10 / WinUI 3, Windows 10 1809 이상.
- Native AOT + trimming, 런타임과 Windows App SDK를 포함하는 unpackaged 배포.
- x64 / ARM64. WebView, WPF, WinForms, OpenCV를 사용하지 않음.
- WinUI 기본 Fluent 컨트롤, 40px 사용자 지정 제목 표시줄, Windows 11 Mica.
- Windows 10에서는 일반 테마 배경으로 대체.
- 시스템 / 밝게 / 어둡게 테마를 사용자별로 기억. 판서 배경과 카메라의 어두운 화면은 콘텐츠 전용 색상을 유지.
- Preview와 동일한 Win2D 렌더러, source-generated P/Invoke 및 JSON 직렬화 방식.

## 기능과 구조

앱을 실행하면 시작 화면과 네이티브 트레이 아이콘이 표시됩니다.
트레이를 클릭하면 시작 화면을 열고, 오른쪽 클릭 메뉴로 모드를 선택하거나 종료합니다.

트레이와 각 모드는 별도 프로세스입니다. 모드를 전환하면 기존 판서 창은 숨겨져 내용이 유지됩니다.
각 모드에서 해당 컨트롤만 생성합니다. 카메라 모드를 숨기면 스트림을 해제합니다.
종료할 때 저장하지 않은 판서가 있으면 저장 / 버리기 / 취소를 선택합니다.

- 키보드: 크기, 색상, 굵게, 기울임, 밑줄, Markdown/TXT 열기 및 저장.
- 디지털 판서: 펜 3개/형광펜/지우개/그림 선택을 아이콘 팔레트에서 바로 선택. 선택한 펜을 다시 누르면 색상·두께를 설정합니다.
- 배경: 검정(#000000), 교실 초록 칠판(#123332), 흰색, 투명. 검정·초록·흰색은 전체 화면으로 시작합니다.
  팔레트의 …에서 배경을 선택하며 F11로 전체 화면 전환, Esc로 창 모드에 복귀합니다.
- 칠판/투명 화면에서 마우스 또는 손가락으로 650ms 이상 길게 누른 뒤 떼면 도구 팔레트가 열립니다. X로 종료합니다.
- 그림 넣기: … → 그림 넣기 또는 Ctrl+I. PNG/JPEG/BMP/GIF/TIFF를 불러와 선택 도구로 끌어 옮깁니다.
  …에서 선택 그림을 확대·축소·삭제합니다. Ctrl+E 또는 … → PNG로 내보내기로 그림과 필기를 합쳐 저장합니다.
  선택 테두리와 도구 팔레트는 저장 이미지에 포함되지 않습니다.
- 편집 파일: Ctrl+S로 .dboard 저장, Ctrl+O로 열기, Ctrl+Shift+S로 다른 이름 저장. 선의 좌표·굵기·색·스타일,
  그림의 위치·크기, 도형과 그라데이션, 배경을 보존합니다. 그림이 파일 안에 포함되어 원본 경로가 없어도 열 수 있습니다.
  PNG 내보내기는 편집 파일 저장을 대신하지 않습니다.
- 도형: 사각형·원/타원·삼각형·직선. 선택 도구로 이동하고 도형 메뉴 → 선택 개체 속성에서 너비·높이,
  면 채움, 선 굵기와 면/선 색상을 변경합니다. 면과 선 각각 단색/두 색 선형 그라데이션을 지정합니다.
- 창 모드에서는 제목 표시줄로 이동하고 가장자리로 크기를 조절합니다. 다른 모드를 다녀와도 창 모드를 유지합니다.
- 투명 모드: Win32 layered window에 Win2D로 판서. 화면 조작을 켜면 아래 창으로 입력을 통과.
  도구 모음에서 판서로 돌아가거나 도구 모음에 포커스가 있을 때 Esc를 누릅니다.
- 실물화상기: USB 카메라 목록, 연결 갱신, 100–400% 확대, 90도 회전, PNG 저장,
  지원 장치의 자동초점 및 조명 LED 제어.
- 언어: Windows 표시 언어가 한국어이면 한국어, 그 외 영어. JSON 언어팩과 영어 내장 폴백.
- 오류 로그: `%LOCALAPPDATA%\\DBoard\\Logs`.

## 편집 파일 형식

`.dboard`는 버전이 있는 `board.json`과 `pictures/*.png`를 담은 ZIP입니다. JSON은 Native AOT에서 소스 생성 직렬화를 사용합니다.
좌표와 크기는 판서 화면의 논리 좌표이며, 창 크기가 달라져도 저장된 좌표를 임의로 다시 계산하지 않습니다.
불러오기 중 문제가 생기면 기존 판서는 유지합니다. 저장은 임시 파일에 완성한 뒤 교체합니다.

## 파일

| 위치 | 역할 |
| --- | --- |
| App / Program | WinUI 시작, 프로세스 수명 |
| TrayHost / TrayIcon / TrayCommands / ModeWindows | 네이티브 트레이, 단일 실행, IPC, 모드 프로세스 |
| MainWindow | WinUI 셸과 모드별 도구 모음 |
| BoardMarkdown / BoardFiles | 네이티브 문서 서식과 파일 저장 |
| BoardInk / OverlayWindow | Win2D 필기와 투명 데스크톱 창 |
| Camera / CameraDevices / WindowsCamera | 네이티브 USB 카메라 |
| Appearance | Mica와 테마 저장 |
| Update / Updater | 업데이트 검사, SHA-256 검증, 교체와 실패 시 롤백 |

## 빌드

Windows, .NET 10 SDK, Visual Studio C++ 빌드 도구와 Windows SDK가 필요합니다.

```powershell
dotnet publish DBoard.csproj -c Release -r win-x64 -p:Platform=x64 -o out/win-x64
dotnet publish Updater/DBoard.Updater.csproj -c Release -r win-x64 -o out/updater-x64
Copy-Item out/updater-x64/DBoardUpdater.exe out/win-x64/
```

ARM64는 `win-arm64`, `-p:Platform=arm64`로 빌드합니다.
WPF의 .NET 8 배포 방식과 호환되는 프로젝트 설정이 아닙니다.

## 배포

GitHub Actions가 x64 / ARM64 각각 Native AOT 앱과 updater를 빌드합니다.
Preview와 같은 portable ZIP, Inno Setup 사용자별 설치 파일, 별도 디버그 심볼을 만듭니다.
관리자 권한과 별도 .NET 설치가 필요하지 않습니다.

`v*` 태그를 푸시하면 GitHub Release와 업데이트 매니페스트를 생성합니다.
DBoard는 DBoard 전용 설치 경로, 레지스트리 키, AppId와 업데이트 주소를 사용합니다.
업데이트 전 모든 판서 창에 저장 확인을 요청합니다. 취소하거나 종료되지 않으면 업데이트를 중단하며,
실행 중인 판서 프로세스를 강제 종료하지 않습니다.

## 검증 상태

이 전환은 실제 Windows x64/ARM64 Native AOT 빌드와 장치 테스트를 통과한 뒤 배포해야 합니다.
카메라 제조사 전용 기능, 다중 모니터 DPI, 투명 창의 펜/터치 입력은 실제 장치 검증이 필요합니다.
