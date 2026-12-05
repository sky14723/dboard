# DBoard

수업용 Windows 앱입니다. 시작 화면과 공통 모드 전환 메뉴에서 키보드 판서, 터치 판서, 디지털 실물화상기를 열 수 있습니다.

- 키보드 판서 화면을 클릭하고 글자를 입력합니다. 상단에서 크기, 색상, 굵기, 기울임, 밑줄을 바꿀 수 있습니다.
- 터치 판서는 블랙보드, 화이트보드, 투명 배경을 지원합니다. 투명 모드의 **화면 조작**을 켜면 뒤에 열린 앱을 조작할 수 있습니다. 툴바의 **판서로 돌아가기**로 다시 그립니다.
- 디지털 실물화상기의 카메라 목록에는 Windows에서 감지한 USB 카메라가 이름으로 표시됩니다. 연결하거나 분리하면 목록이 갱신됩니다. 줌과 회전은 표시 영상과 PNG 캡처에 적용됩니다. 자동초점은 카메라와 드라이버가 지원해야 합니다.
- Windows에서 조명 제어를 지원하는 카메라를 선택하면 **LED 켜기 / LED 끄기** 버튼이 나타납니다.

## Windows 빌드 다운로드

GitHub의 **Actions → DBoard Windows**에서 성공한 실행을 열고 **Artifacts → DBoard-Windows-x64**를 다운로드합니다. ZIP을 한 폴더에 모두 풀고 `DBoard.exe`를 실행합니다. 빌드에는 .NET 런타임이 포함되어 있습니다. 카메라 라이브러리는 Windows용 Microsoft Visual C++ x64 런타임을 사용합니다.

코드를 푸시하면 워크플로가 실행됩니다. **Run workflow**로 다시 빌드할 수도 있습니다.

## 로컬 빌드

Windows에 .NET 8 SDK를 설치한 후 아래 명령을 실행합니다.

```powershell
dotnet publish DBoard.csproj -c Release -r win-x64 --self-contained true -o artifacts/DBoard
```
