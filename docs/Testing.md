# 서버 테스트 가이드

Atrium에서 봇 9명과 플레이하거나 K/D/A 집계를 재현하려면 [9봇 개인전 테스트](BotPractice.md)를 참고하세요.

단계별 구현 계획의 이동·스냅숏 검증은 저장소 루트에서 다음 명령으로 실행합니다.

```powershell
dotnet run --project tests/DeathWish.ConnectionTests -c Release -- --player-sync
```

입력 시퀀스·250ms 만료·이동 속도, 전체 스냅숏과 전송 병합을 검사한 뒤 실제 TCP 클라이언트 2개로 입장·이동·동일 틱 스냅숏·퇴장·서버 종료를 확인합니다. 서버 수명 주기 검사는 사선에 엄폐물이 없는 `Flat` 맵을 명시하므로 기본 맵 선택에 영향을 받지 않습니다. 성공 시 종료 코드는 0입니다. TCP 연결이 제한된 환경에서는 실패 원인을 확인해야 하며 Unity Play 모드 검증은 별도로 수행합니다.

총구 기준 사격은 저장소 루트에서 `dotnet run --project tests/DeathWish.ConnectionTests -c Release -- --muzzle-shots`로 검사합니다. 총신이 벽에 닿으면 발사 이벤트와 피해가 모두 없어야 합니다. 총신은 자유롭고 사선만 벽에 가리면 벽 탄착과 발사 이벤트가 생깁니다. 100m 사거리, 방벽 소유자, 클릭 당시 총구의 리와인드도 확인합니다.

Windows의 VS Code와 Unity에서 DeathWish 서버를 수동으로 확인하는 방법입니다. 먼저 **서버 실행 → 클라이언트 접속 → 이동 → 두 클라이언트 동기화** 순서로 진행합니다.

## 1. 준비

- VS Code에서 `deathwish-server` 저장소를 엽니다.
- **터미널 → 새 터미널**에서 PowerShell 터미널을 만듭니다. 모든 실행 명령은 저장소 루트 기준입니다.
- .NET 10 SDK가 필요합니다. `dotnet --list-sdks`로 `10.0.x` 설치 여부를 확인합니다.
- 옆 폴더의 `deathwish-client` 프로젝트를 Unity `6000.3.11f1`로 엽니다.
- 이 파일을 연 뒤 `Ctrl+Shift+V`를 누르면 Markdown 미리보기를 볼 수 있습니다.

```powershell
Set-Location C:\Users\gunwo\Projects\DeathWish\deathwish-server
```

제품 클라이언트의 시작 씬은 `MainMenu`입니다. 서버 설치기로 별도 Unity 프로젝트에 구성한 진단용 `SyncTestScene`의 입력칸과 버튼은 [연동 가이드](../integrations/Unity/README.md)에서 설명합니다.

## 2. 서버 실행 — 터미널 A

테스트 조건을 방 2개, 30Hz로 맞춘 뒤 실행합니다. 아래 환경변수는 현재 터미널과 여기서 실행한 서버에 적용되며 `.env` 파일은 수정하지 않습니다.

```powershell
$env:SERVER_ROOM_COUNT = '2'
$env:SERVER_TICK_RATE = '30'
dotnet run --project src/DeathWish.Server -- 127.0.0.1 7777
```

정상적으로 실행되면 다음 로그가 나옵니다. 서버 터미널은 그대로 실행해 둡니다.

```text
Listening on 127.0.0.1:7777. Rooms: 2. Tick rate: 30 Hz. Press Ctrl+C to stop.
```

| 항목 | 이 가이드의 테스트 설정 |
| --- | --- |
| 접속 주소 | `127.0.0.1:7777` |
| 사용 가능한 방 | `1`, `2` |
| 월드 갱신 | 초당 30회 |
| 전체 플레이어 스냅숏 전송 | 초당 10회 |
| 최대 이동 속도 | 초당 5m |
| 이동 입력 만료 | 새 입력이 없으면 250ms 후 정지 |

서버는 시작할 때 **주소·포트 실행 인자 → 프로세스 환경변수 → `server.yaml` → 코드 기본값** 순서로 설정을 적용합니다. 기본 YAML 파일을 찾지 못하면 작업 폴더의 `.env`를 읽습니다.

## 3. 기본 접속·Echo·방 입장 — 터미널 B

VS Code에서 두 번째 PowerShell 터미널을 열고 실행합니다.

```powershell
dotnet run --project mockclient/DeathWish.MockClient.Console -- 127.0.0.1 7777
```

`Connected.`가 나오면 **아래 내용은 PowerShell 명령이 아니라 실행 중인 MockClient에 입력**합니다. 한 줄씩 입력하고 Enter를 누릅니다.

```text
hello
/join 1
```

예상 결과입니다. PlayerId와 ServerTick은 실행마다 달라질 수 있습니다.

```text
Sent: hello
Received: hello
Echo PASS
Join room 1: Success
World ready: PlayerId=..., ServerTick=..., Spawn=(0, 0, 0)
```

- `Connected.`는 TCP 연결 성공입니다.
- `Join room 1: Success` 다음에 `World ready`까지 나와야 월드 입장이 완료된 것입니다.
- Echo는 보낸 클라이언트에게만 돌아옵니다. 다른 클라이언트에게 전달하는 채팅 기능은 아닙니다.
- 이 클라이언트는 `/quit`을 입력해 종료합니다. 다음 단계에서 별도 창으로 다시 실행합니다.

## 4. MockClient WASD 이동 — 별도 콘솔 창

**`/wasd`는 VS Code 통합 터미널과 Windows Terminal 탭에서 지원하지 않습니다.** 입력 포커스를 정확히 구분하기 위해 독립된 Windows Console Host 창을 사용합니다.

VS Code의 터미널 B에서 아래 명령으로 지원되는 창을 엽니다. 런처는 기본 주소 `127.0.0.1:7777`로 접속합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\mockclient\Start-MockClient.ps1
```

새 콘솔 창에서 한 줄씩 입력합니다.

```text
/join 1
/wasd
```

| 조작 | 확인할 결과 |
| --- | --- |
| W / S | 앞으로 / 뒤로 이동하며 좌표 변경 |
| A / D | 좌우 이동하며 좌표 변경 |
| 왼쪽 / 오른쪽 방향키 | 이동 기준 방향인 `Yaw` 변경 |
| W+D 등 대각선 입력 | 정상 이동, 회전하면서 눌러도 연결 유지 |
| 모든 이동 키 놓기 | 좌표가 멈춤 |
| 다른 창 클릭 | 이동 정지, 다른 창에서 WASD를 입력해도 이동하지 않음 |
| Esc | 정지 후 명령 입력 모드로 복귀 |
| 명령 모드에서 `/quit` | 연결 종료 |

WASD 모드에는 서버에서 받은 위치가 아래 형태로 표시됩니다.

```text
Tick ...: (X, Y, Z)  Players=1  Yaw=...
```

움직이지 않아도 Tick은 증가해야 합니다. 다른 테스트 클라이언트가 없다면 Players는 1입니다. 이 창을 연결한 상태로 두고 Unity 테스트를 이어갑니다.

## 5. Unity 접속과 이동

1. `deathwish-client`의 `Assets/DeathWish/Scenes/MainMenu.unity`에서 **Play**를 누릅니다.
2. Bob이 보이는 화면에서 **옵션**을 열고 서버 주소 `127.0.0.1`, 포트 `7777`을 입력해 **적용**합니다. 이 가이드의 서버 포트가 클라이언트 초기값 `17779`와 다르므로 먼저 맞춥니다.
3. **매치 시작**을 누릅니다. 다른 참가자가 없는 테스트 서버라면 앞서 실행한 MockClient와 같은 1번 방에 입장합니다. MockClient 콘솔의 `Players`가 2로 늘어나는지 확인합니다.
4. 게임 창에서 바로 WASD로 이동하고 마우스로 시점을 회전합니다. 에디터 Scene 뷰에서 위치 Gizmo를 켜면 플레이어 ID와 위치도 확인할 수 있습니다.
5. **Esc**를 눌러 이동 입력을 멈춥니다. **계속하기**는 현재 매치로 돌아가고 **메인 화면으로**는 방을 나옵니다.

## 6. 두 클라이언트 동기화·방 분리

Unity와 MockClient가 새 서버의 1번 방에 들어온 상태에서 진행합니다.

| 순서 | 수행 방법 | 정상 결과 |
| --- | --- | --- |
| 1 | Unity에서 Esc로 메뉴 열기 | MockClient에는 여전히 `Players=2` 표시 |
| 2 | MockClient에서 W를 약 2초간 누른 뒤 놓고 Unity에서 **계속하기** | 같은 방에서 상대가 이동한 위치를 확인 |
| 3 | MockClient에서 이동 키를 누르다가 다른 창으로 포커스 이동 | 입력이 정지하고 다음 스냅숏에서 상대도 멈춤 |
| 4 | MockClient에서 Esc, 이후 `/quit` | Unity에서 상대가 사라짐 |
| 5 | 새 MockClient에서 `/join 2`, `/wasd` | 별도 방의 MockClient에는 `Players=1` 표시 |
| 6 | 2번 방의 MockClient에서 이동 | 1번 방의 Unity 화면에 해당 상대가 나타나지 않음 |

한 연결에서 바로 다른 방으로 이동하는 기능은 없습니다. 방을 바꾸려면 연결을 끊고 다시 접속합니다. 두 화면의 Tick이 순간적으로 다르게 보이는 것은 수신·화면 갱신 시점 차이일 수 있습니다. 같은 틱의 스냅숏 일치 여부는 자동 테스트에서도 검사합니다.

## 7. 예외 상황 확인

MockClient의 명령 모드에서 수행합니다. WASD 모드였다면 Esc를 먼저 누릅니다. 아래 방 관련 결과는 서버를 방 2개로 실행했을 때 기준입니다.

| 상황 | 수행 방법 | 정상 결과 |
| --- | --- | --- |
| 존재하지 않는 방 | 새 연결에서 `/join 99` | `RoomNotFound`, 연결은 유지 |
| 방 입장 전 이동 | 새 연결에서 `/move 1 0` | 먼저 방에 입장하라는 안내 |
| 중복 입장 | 방 1 입장 후 다시 `/join 1` | `Success`, 기존 PlayerId 유지, 플레이어 수 증가 없음 |
| 연결 유지 상태에서 방 변경 | 방 1 입장 후 `/join 2` | `AlreadyInAnotherRoom`, 기존 방 유지 |
| 범위를 벗어난 방향 | `/move 2 0` | 클라이언트에서 입력 범위 안내, 전송하지 않음 |
| 한 번만 이동 입력 전송 | `/move 1 0` 후 추가 입력 없이 대기 | 같은 방의 Unity에서 잠깐 이동한 뒤 정지 |
| 명시적 정지 | `/move 0 0` | 이동 정지 |
| 서버 종료 | 서버 터미널 A에서 `Ctrl+C` | 클라이언트에서 연결 종료 감지 |

`/move`는 입력을 한 번만 보내므로 계속 이동하지 않습니다. 좌표도 일반 명령 모드에 매번 출력하지 않으므로 같은 방의 Unity로 관찰하거나 `/wasd`로 돌아가 좌표를 확인합니다. 잘못된 패킷을 서버가 직접 거부하는지는 자동 테스트에서 확인합니다.

서버 종료 시 `World loop stopped. Ticks: ...` 로그를 확인합니다. 이후 같은 서버 실행 명령으로 재시작해 포트가 정상적으로 다시 열리는지도 확인합니다. 클라이언트는 다시 접속해야 합니다.

## 8. 자동 테스트

새 PowerShell 터미널에서 실행합니다. 테스트 실행 파일이 필요한 서버와 임시 포트를 자체적으로 생성하므로 수동 서버를 먼저 켤 필요는 없습니다.

```powershell
dotnet run --project tests/DeathWish.ConnectionTests
$LASTEXITCODE
```

| 종료 코드 | 의미 |
| --- | --- |
| `0` | 자동 테스트 전체 통과 |
| `2` | TCP 권한 제한으로 네트워크 테스트 일부 생략. 전체 통과로 기록하지 않음 |
| 그 외 | 실패. 출력된 예외·빌드 오류 확인 |

주요 검증 범위는 패킷 분할·병합과 잘못된 입력, 방 입장·퇴장, 틱 기반 이동·입력 만료, 스냅숏·방 분리, 느린 연결의 출력 제한, 실제 TCP 접속과 서버 종료입니다. 이 저장소는 실행형 테스트 프로그램을 사용하므로 위의 `dotnet run` 명령으로 수행합니다.

Unity 연동 파일을 변경했을 때 추가로 확인합니다.

```powershell
dotnet build tests/DeathWish.UnityCompileChecks
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Verify-UnityInstall.ps1
```

- UnityCompileChecks는 설치된 `6000.3.11f1` API로 C#을 컴파일합니다. Play 모드나 실제 렌더링 검증을 대신하지 않습니다.
- Verify-UnityInstall은 별도의 임시 프로젝트에서 설치·복구를 검사합니다. 실제 `deathwish-client`에 적용하는 명령이 아닙니다.

## 9. 문제가 생겼을 때

| 증상 | 확인할 항목 |
| --- | --- |
| 접속 거부 또는 연결 시간 초과 | 서버의 Listening 로그, IP·포트 일치 여부. 클라이언트 접속·입장은 5초 제한 |
| 서버 포트 바인딩 실패 | 같은 주소·포트의 서버를 중복 실행했는지 확인. 기존 서버는 해당 터미널에서 Ctrl+C로 종료 |
| `Server configuration error` | 시작 시 읽은 YAML 또는 `.env`의 문법과 설정값을 확인합니다. 방 개수·틱 레이트는 양수여야 합니다. |
| VS Code에서 `/wasd` 거부 | `mockclient/Start-MockClient.ps1`로 독립 콘솔 실행 |
| MockClient의 Tick 또는 Players가 0 | `/join 1` 직후 `World ready`가 출력되는지 확인 |
| Unity에서 움직이지 않음 | 매치에 들어간 뒤 **계속하기**, Game 뷰 포커스, Active Input Handling 설정 확인 |
| 상대 플레이어가 보이지 않음 | 같은 방에 접속했는지 확인하고 한쪽을 원점에서 이동. 마우스로 카메라 시점을 돌리거나 Scene 뷰 Gizmos로 상대 좌표 확인 |
| 처음부터 빈 화면 또는 전투 씬이 열림 | `MainMenu.unity`를 열어 Play합니다. Windows Build Profiles의 활성 씬 순서는 `MainMenu`, `SyncTestScene`입니다. |
| Unity `Char: 65279` 또는 `inputlegacy` 패키지를 찾을 수 없음 | 아래 manifest 복구 명령 실행 |
| 알 수 없는 패킷·구버전 DLL 오류 | 서버와 클라이언트를 같은 소스 버전으로 빌드하고 Unity 설치 스크립트 재실행 |
| `NU1900` | NuGet 취약점 정보 조회 경고. 빌드 실패 여부와 자동 테스트 종료 코드를 별도로 확인 |
| `SKIP TCP lifecycle tests` | 실행 환경에서 TCP가 허용되지 않음. 로컬에서 다시 실행해 종료 코드 0 확인 |

Unity를 종료한 상태에서, manifest의 두 가지 알려진 오류만 복구할 때:

```powershell
powershell -ExecutionPolicy Bypass -File .\integrations\Unity\Repair-Manifest.ps1 -UnityProject ..\deathwish-client
```

프로토콜·Core DLL이나 Unity 스크립트를 수정한 뒤 연동 파일까지 갱신할 때:

```powershell
powershell -ExecutionPolicy Bypass -File .\integrations\Unity\Install.ps1 -UnityProject ..\deathwish-client
```

## 10. 수동 확인 체크리스트

실제로 확인한 항목만 체크합니다.

- [ ] 서버가 지정한 주소·포트에서 실행된다.
- [ ] Echo PASS와 World ready를 확인했다.
- [ ] MockClient WASD 이동·회전·정지가 정상이다.
- [ ] Unity 시작 시 Bob과 메인 메뉴가 보인다.
- [ ] **매치 시작** 후 전투 HUD가 나타나고 MockClient의 플레이어 수가 증가한다.
- [ ] WASD로 위치가 바뀌고, 마우스로 시점을 돌리면 3인칭 카메라가 회전한다.
- [ ] 같은 방에 입장한 두 클라이언트가 서로의 이동을 볼 수 있다.
- [ ] 상대 이동과 접속 종료가 다른 클라이언트에 반영된다.
- [ ] 다른 방의 플레이어는 보이지 않는다.
- [ ] 포커스가 없을 때와 입력 갱신이 없을 때 이동이 멈춘다.
- [ ] 서버 종료를 클라이언트가 감지하고, 서버 재실행·재접속도 성공한다.
- [ ] 자동 테스트가 생략 없이 종료 코드 0으로 완료된다.

## 11. Unity Animator 걷기 재생

Unity 메인 화면에서 **매치 시작**을 누릅니다. 같은 방에 있는 MockClient를 움직이면 Unity에 원격 Bob의 보행이 표시됩니다. 서버는 수평 이동에서 방향·걷기 여부·누적 주기를 계산합니다. 입력을 놓거나 벽에 막혀 이동이 멈추면 주기가 고정되고 Unity는 정지 자세로 전환합니다. 이동·점프·충돌·명중 판정은 서버가 처리합니다.

Unity는 이동 입력과 카메라의 좌우·상하 각도를 함께 전송합니다. 서버는 두 각도를 위치·보행 상태와 함께 스냅숏에 담습니다. 로컬 캐릭터는 현재 카메라를 즉시 따르고 원격 캐릭터는 100ms 지연 타임라인에서 위치·보행 주기·조준 방향을 함께 보간합니다. Bob의 Animator는 이 주기에 맞춰 `ShooterWalk.anim`을 재생합니다. 원본 FBX의 골반·다리·발목·발가락 움직임을 사용하고, 한 주기의 수평 전진량은 클립에서 제거했습니다. **Show Position Gizmos**를 켜면 최신 서버 틱의 발 위치(자홍색 원)와 화면에 보간된 발 위치(청록색 마름모)를 비교할 수 있습니다.

- **원본 대조** — 서버 옆에 `deathwish-assets`를 놓고 서버 루트에서 `python3 tools/animation/bake_unity_locomotion.py --unity-editor "/path/to/Editor/Unity" --check`를 실행합니다. Unity 6000.3.11f1에서 ShooterPack의 `walk forward.fbx`와 Bob을 임포트해 생성한 클립을 체크인된 리소스와 비교합니다. 서버와 클라이언트 빌드는 생성된 파일을 사용합니다.
- **서버와 전송** — ConnectionTests에서 기존·신규 스냅숏을 요청하는 클라이언트의 혼합 접속, 보행 상태·주기, 입력 만료와 피격 판정을 검사합니다. 기존 17번 스냅숏과 박스 리그의 60Hz 관절각 테이블은 Blender와 `python3 tools/animation/bake_walk.py --check`로 따로 검증합니다.
- **Unity Play 모드** — 별도 클라이언트 복사본의 `Assets/Editor`에 서버의 `tests/UnitySceneChecks/Editor/{ServerAnimationSceneCheck,ServerAnimationPoseReferenceCheck,ShooterAimSceneCheck}.cs` 세 파일을 복사하고 `-executeMethod DeathWish.Client.Editor.ServerAnimationSceneCheck.Run`을 실행합니다. Bob이 포함되어 있으면 Animator의 정지·보행·정지 전환, 하체 본과 클립의 일치, 오른손 손잡이·왼손 지지점과 발사 시 총구 위치를 검사합니다. 실제 서버의 원격 Bob까지 검증하려면 `DW_ANIMATION_TEST_PORT`에 로컬 서버의 TCP 포트를 지정하고 `DW_ANIMATION_REQUIRE_BOB=1`을 함께 설정합니다. 검사가 같은 방에 두 클라이언트로 접속해 제자리 시선 전환과 이동 중 원격 조준 방향을 확인합니다. Bob의 스킨과 AR 모델에서 발 높이, 양손의 소켓 위치 오차와 조준 시 총구 각도를 측정합니다. 좌클릭 시 로컬 반동이 즉시 시작되고 같은 방에 접속한 관찰자에게도 사격이 보이는지 확인합니다.

관련 문서 [프로토콜](Protocol.md), [구현 계획](ImplementationPlan.md), [Unity 연동 상세](../integrations/Unity/README.md), [개발 기록](devlog/README.md).

### MockClient shooting commands

Run `dotnet run --project mockclient/DeathWish.MockClient.Console -- 127.0.0.1 17779`.
Enter `/joinshoot 2` to subscribe to aimed gait snapshots and shot events.
Use `/aim 90 0`, `/move 0 1`, `/jump`, and `/fire` to send actions.
Aim uses world-space degrees, positive pitch looks down. Changing aim stops movement.
Use `/state` after actions to print the latest gait and drain raycast results and shot events.
A second MockClient in the same room can use `/state` to observe replicated shots.
Movement requires refresh and expires on the server. `/wasd` remains the existing movement-only mode.
### Unity 전투 피드백 검사

클라이언트의 독립 테스트 복사본에 서버의 `tests/UnitySceneChecks/Editor/CombatFeedbackSceneCheck.cs`를 `Assets/Editor` 아래에 넣고 Unity를 `-batchmode -projectPath <테스트 복사본> -executeMethod DeathWish.UnitySceneChecks.CombatFeedbackSceneCheck.Run`으로 실행한다. 이 검사는 서버 연결 없이 피격 방향·부활 처리, 혈관 마스크, 발사음과 발걸음 재생 경로를 확인한다. 실제 플레이 조작 순서는 클라이언트 `docs/Testing.md`의 전투 피드백 항목에 있다.

## 3대3 팀전 검증

서버 저장소에서 실행한다. 첫 명령은 규칙을 서버 틱으로 검증한다. 두 번째는 독립 루프백 서버에서 실제 시간으로 여섯 세션을 연결해 3초 카운트다운과 5분 전투를 진행한다.

```powershell
dotnet run -c Release --project tests/DeathWish.ConnectionTests -- --team-match
dotnet run -c Release --project tests/DeathWish.ConnectionTests -- --team-playtest
```

Unity에서 **Tools → DeathWish → Build 3v3 Playtest Player**로 Windows 플레이어를 만든 후 다음 명령으로 양 팀 화면을 함께 확인한다. 이 명령은 임시 서버, 블루·레드 Windows 플레이어 한 개씩, 나머지 네 자리를 채우는 MockClient를 시작한다. 결과 화면과 메뉴 복귀까지 확인하면 이 실행에서 만든 프로세스가 종료된다. 양 팀의 HUD와 결과 PNG, 플레이어 로그가 `test-results/team-playtest/<실행 ID>`에 생성된다.

```powershell
dotnet run -c Release --project tests/DeathWish.ConnectionTests -- --team-hybrid .local/team-3v3-client/deathwish-client.exe
```

직접 조작할 때는 클라이언트 저장소 `docs/Testing.md`의 3대3 팀 데스매치 항목을 따른다.
