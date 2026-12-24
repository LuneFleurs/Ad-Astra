# Ad Astra

**[Windows x64용 EXE 다운로드](https://github.com/LuneFleurs/Ad-Astra/releases/latest/download/Ad-Astra.exe)** · [빌드 기록](https://github.com/LuneFleurs/Ad-Astra/actions/workflows/build.yml)

Ad Astra는 **Windows용 카카오톡**(Qt 버전)과 함께 쓰는 트레이 앱입니다.

메인 창 하단의 광고를 숨기고 그 자리까지 친구 목록과 채팅 목록을 늘립니다.  
채팅방이 화면 왼쪽 위 모서리에 열리면 이전 위치로 옮깁니다.

![두 옵션을 모두 켠 Ad Astra 설정 창](assets/settings.png)

## 시작하기

`Ad-Astra.exe`를 실행하세요.

> .NET 설치 안내가 나타나면 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/ko-kr/download/dotnet/10.0)을 설치하세요.

## 사용법

카카오톡과 Ad Astra 중 어느 쪽을 먼저 실행해도 됩니다.  
설정 창을 닫아도 Ad Astra는 트레이에서 계속 작동합니다.

- **설정 열기:** 작업 표시줄의 알림 영역에서 노란 별 아이콘을 클릭하세요.
- **광고 다시 표시하기:** 별 아이콘을 마우스 오른쪽 버튼으로 클릭하고 **종료 및 복원**을 선택하세요.

| 설정 | 동작 |
| --- | --- |
| 좌상단에 열린 채팅방을 이전 위치로 복원<br>기본값: **켜짐** | 이미 열려 있는 방과 새로 여는 방을 모두 확인합니다.<br>정상 위치에 있는 창은 옮기지 않습니다. |
| Windows 로그인 시 자동 실행<br>기본값: **꺼짐** | 로그인하면 설정 창을 띄우지 않고 트레이에서 시작합니다. |

왼쪽 위에 열린 채팅방의 위치 기록이 없으면 가장 최근에 저장한 다른 채팅방의 위치로 옮깁니다.  
아직 저장한 위치가 하나도 없으면 카카오톡 메인 창 옆에 띄웁니다.

메인 창과 이미지 뷰어는 각각 마지막 크기로 열립니다. 채팅방마다 창 크기를 따로 기억합니다.  
창을 최대화하거나 최소화해도 그 전에 쓰던 크기를 유지합니다. 채팅방 위치 복원을 꺼도 창 크기는 복원합니다.

## 실행 파일 이동과 삭제

- **이동:** 자동 실행을 켜 둔 채 Ad Astra를 종료한 뒤 `Ad-Astra.exe`를 이름 그대로 옮기세요.  
  새 폴더에서 한 번 실행하면 자동 실행 경로가 바뀝니다.
- **삭제:** 자동 실행을 끄고 **종료 및 복원**을 선택한 뒤 `Ad-Astra.exe`를 삭제하세요.

실행 파일을 삭제해도 창 크기와 채팅방 위치, 복원 설정은 아래 레지스트리 키에 남습니다.

`HKEY_CURRENT_USER\Software\Ad Astra\ChatPositions`

Ad Astra는 창 제목의 SHA-256 해시로 채팅방을 구분합니다. 제목이 같은 방은 위치와 크기를 공유합니다.  
대화 내용은 읽거나 저장하지 않습니다.

## 알아둘 점

Ad Astra는 카카오톡 창의 표시 영역을 조정합니다.  
광고 요청 자체를 차단하거나 카카오톡 설치 파일을 수정하지 않습니다.  
창을 최대화하면 목록을 늘리지 않고 광고 영역만 잘라냅니다.  
카카오톡 업데이트로 창 구조가 바뀌면 일부 기능이 작동하지 않을 수 있습니다.

## 라이선스

Ad Astra는 카카오와 무관한 비공식 프로젝트입니다.  
[MIT 라이선스](LICENSE)에 따라 사용·수정·재배포할 수 있습니다.

## 개발자용 빌드 방법

Windows x64용 실행 파일을 만들려면 [.NET 10 SDK (x64)](https://dotnet.microsoft.com/ko-kr/download/dotnet/10.0)가 필요합니다.  
SDK에는 데스크톱 런타임도 들어 있습니다.

프로젝트 폴더에서 PowerShell을 열고 다음 명령을 실행하세요.

```powershell
dotnet publish .\AdAstra.csproj -c Release
& ".\dist\Ad Astra.exe"
```
