# AutoHunt · 벨제붑 자동사냥

디아블로 1 HD 벨제붑 1.045 싱글플레이용 비공식 Windows 도우미입니다. 마우스 포인터를 옮기지 않고 전투, 던전 탐색, 아이템 수집을 진행합니다.

**[Windows x64 실행 파일 받기](https://github.com/2DP/diablo1-auto/releases/latest/download/AutoHunt.exe)** · [사용 안내](https://2dp.github.io/diablo1-auto/) · [릴리스 목록](https://github.com/2DP/diablo1-auto/releases)

## 시작하기

1. Windows 10 또는 11 x64에서 릴리스의 **Assets**를 열고 **AutoHunt.exe**를 받습니다. .NET 런타임이 포함되어 있어 별도 설치가 필요 없습니다. 게임은 별도로 준비하세요.
2. 세이브를 백업하고 원하는 폴더에서 도우미를 실행합니다. **게임 위치 → 찾아보기**에서 지원되는 `Belzebub.exe` 또는 `Belzebub-ChainFix.exe`를 선택하고 **저장 및 적용**을 누릅니다.
3. **게임 실행**을 누르거나 직접 게임을 엽니다. 던전에서 메뉴와 인벤토리를 닫고 **X**를 누릅니다.

| 키 | 동작 |
| --- | --- |
| X | 시작 또는 정지 |
| Esc | 정지 |
| End | 도우미 종료 |

창을 바꾸거나 다른 층으로 이동하면 정지합니다. 이미 게임에 전달한 행동 하나는 마칠 수 있습니다.

## 동작과 설정

- **몬스터 → 상자와 책장 → 아이템** 순으로 처리합니다. 같은 종류에서는 가까운 대상을 먼저 고르고 접근이 어려울 때까지 유지합니다.
- 미방문 구역 탐색, 벽 우회, 문과 상자·책장 열기, 공격 거리, 알림음을 설정할 수 있습니다.
- 기본 수집 대상은 50골드 이상, 레어·유니크 장비, 풀 힐링·활력·풀 활력 포션, 모든 마법책과 타운포탈 스크롤입니다. 게임 자체의 자동 줍기는 별도로 작동할 수 있습니다.
- 설정은 `%LOCALAPPDATA%\BelzebubAutoHunt\settings.xml`에 저장됩니다. 자세한 내용은 [사용 설명서](AutoHunt.txt)를 참고하세요.

![골드와 장비 등급 설정 화면](docs/dashboard.png)

## 사용 전 확인

지원하는 실행 파일의 이름과 해시를 확인합니다. 실행 중인 게임 메모리를 읽고 행동 대기열에 명령을 기록하므로 오작동 가능성이 있습니다. 게임이 행동 대기열을 해제하면 윈도우 포인터를 옮기지 않고 활성 게임 창에 클릭 메시지를 최대 세 번 보내 복구를 시도합니다. 복구가 안 되면 직접 한 칸 이동하세요. 오프라인 싱글플레이에서만 사용하고 첫 실행은 안전한 장소에서 지켜보세요. 자동 회복, 함정 해제, 잠긴 문 열기와 계단 이동은 지원하지 않습니다.

## 소스에서 빌드

Windows x64와 .NET 10 SDK가 필요합니다. 프로젝트 폴더에서 PowerShell로 실행하세요.

```powershell
dotnet publish AutoHunt.csproj -c Release -o dist
$test = Start-Process .\dist\AutoHunt.exe -ArgumentList test -Wait -PassThru
$test.ExitCode
```

테스트가 성공하면 종료 코드는 0입니다. 배포용 파일은 `dist\AutoHunt.exe`입니다.
