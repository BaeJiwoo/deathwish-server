# Atrium 9봇 개인전 테스트

서버가 Atrium에 봇 9명을 입장시킵니다. 혼자 접속하면 플레이어를 포함해 10명이 됩니다. 봇끼리도 서로 공격하므로 직접 처치하거나 다른 봇의 처치를 도와 K/D/A를 확인할 수 있습니다. 아래 명령은 모두 `deathwish-server` 저장소 루트에서 실행합니다.

## Windows 빌드로 플레이하기

1. .NET 10 SDK를 준비합니다. 기본 경로를 쓰려면 이 서버 저장소 옆에 `deathwish-client`를 두고 해당 프로젝트의 Unity 버전(`6000.3.11f1`)에 Windows 빌드 지원을 설치합니다. 다른 위치의 에디터는 환경변수 `DEATHWISH_UNITY_EDITOR`에 `Unity.exe`의 전체 경로를 지정합니다.
2. 아래 두 명령 중 하나를 실행합니다. 기본 플레이어가 없으면 런처가 옆의 클라이언트 프로젝트로 빌드합니다. 클라이언트를 수정했거나 이미 에디터로 열었다면 Unity의 **Tools → DeathWish → Build Windows Practice Client**로 기본 플레이어를 다시 빌드한 뒤 실행합니다. 서버만 받은 경우에는 두 번째 명령에 호환되는 Windows 빌드 경로를 전달합니다.

   ```powershell
   # 기본 빌드 위치: .local\ffa-menu-client\deathwish-client.exe
   .\start-ffa-practice.cmd

   # 다른 위치에 빌드했다면 실제 실행 파일 경로 지정
   .\start-ffa-practice.cmd "C:\Builds\DeathWish\deathwish-client.exe"
   ```

3. 호스트 창에 **접속 가능 · 연습 봇 9명**이 표시되고 Unity에 Bob이 보이면 **매치 시작**에서 캐릭터를 고른 뒤 **선택 확정 · 입장**을 누릅니다. 런처가 전달한 `-practice-ffa`가 접속 대상을 `127.0.0.1:17781`의 2번 방으로 지정합니다. Atrium이 열리면 바로 이동·사격할 수 있습니다.
4. **Esc → 메인 화면으로**를 누르면 방에서 나가고 봇 9명은 남습니다. **매치 시작**에서 캐릭터를 다시 선택하고 입장할 수 있습니다. 플레이어를 종료한 경우 호스트 창의 **게임 입장**으로 새 게임 창을 열 수 있습니다. 봇전 서버를 종료하려면 호스트 창을 닫습니다.

런처는 실행할 때마다 `dotnet publish`로 Windows 호스트를 갱신합니다. 직접 만든 Windows 플레이어를 사용할 때는 Build Profiles에서 `Assets/DeathWish/Scenes/MainMenu.unity`를 첫 번째, 같은 폴더의 `SyncTestScene.unity`를 두 번째 활성 씬으로 포함합니다.

## Unity 에디터에서 플레이하기

에디터의 일반 매치 배정으로 봇전에 들어가려면 새 PowerShell 창에서 아래 서버를 실행합니다. 하나뿐인 방을 Atrium 연습 방으로 설정해 봇 9명이 있는 방에 빈자리 하나를 남깁니다.

```powershell
$env:SERVER_ROOM_COUNT = '1'
$env:SERVER_ROOM_MAPS = 'Atrium'
$env:DEATHWISH_PRACTICE_ROOM = '1'
dotnet run --project src/DeathWish.Server -c Release -- 127.0.0.1 17781
```

클라이언트의 `MainMenu` 씬에서 **Play**를 누릅니다. **옵션**에서 서버 주소 `127.0.0.1`과 포트 `17781`을 **적용**하고 **매치 시작**에서 캐릭터를 고른 뒤 **선택 확정 · 입장**을 누릅니다. 서버가 유일한 방인 1번 방으로 배정합니다. 혼자 입장하면 서버 콘솔의 `[Practice]` 줄에 `bots=9 players=10`이 표시되고 퇴장하면 `players=9`가 됩니다. 서버는 `Ctrl+C`로 종료합니다. 일반 서버를 다시 쓸 때는 옵션에서 해당 포트를 복원합니다.

## K/D/A 확인 기준

| 직접 해 볼 동작 | 내 HUD에서 확인할 변화 |
| --- | --- |
| 살아 있는 상대에게 마지막 피해를 줘 처치 | K가 1 증가 |
| 상대의 공격으로 사망 | D가 1 증가. 부활해도 누적 점수 유지 |
| 상대에게 피해를 주고 5초 이내에 다른 참가자가 그 상대를 처치 | A가 1 증가. 같은 생명의 상대를 여러 번 맞혀도 해당 처치에서는 한 번만 집계 |
| 퇴장 후 같은 방에 다시 입장 | 개인 점수가 0/0/0에서 다시 시작 |

어시스트 시간은 서버 시뮬레이션 시간을 기준으로 하며, 처치 시점까지 같은 방에 있어야 합니다. 서버는 입장과 점수 변경 시 해당 플레이어에게 개인 점수를 전송합니다. 패킷 형식은 [개인 전투 점수 명세](Protocol.md#personal-combat-score)에 있습니다.

## 봇 동작과 자동 검증

봇은 서버 프로세스 안에서 방의 스냅숏을 읽고, 가까운 생존 상대를 골라 이동·조준·사격 입력을 냅니다. 봇마다 교전 거리, 횡이동, 점프, 대시 주기가 다릅니다. 사람과 봇의 명중 판정·피해·사망·부활은 같은 서버 월드에서 처리됩니다. 실제 TCP 접속 수를 늘리는 부하 시험은 [부하 테스트 가이드](../features/load-testing/README.md)를 참고하세요.

Unity를 열지 않고 봇전과 점수 규칙만 검증할 수 있습니다.

```powershell
dotnet run --project tests/DeathWish.ConnectionTests -c Release -- --practice-room
```

- `PASS Atrium practice`는 입퇴장에 따른 인원 변화(9 → 10 → 9), 봇 9명 전원의 이동·사격, 피해·사망·부활, 일반 플레이어 역할의 테스트 클라이언트가 받은 K/D/A를 확인합니다.
- `PASS FFA K/D/A`는 막타·사망 처리, 동일 처치의 어시스트 중복 방지, 기여 후 5초가 지난 경우, 부활과 재입장 때의 점수를 확인합니다.
