# Atrium 9봇 개인전 테스트

서버가 Atrium 2번 방에 봇 9명을 입장시킵니다. 혼자 접속하면 플레이어를 포함해 10명이 됩니다. 봇끼리도 서로 공격하므로 직접 처치하거나 다른 봇의 처치를 도와 K/D/A를 확인할 수 있습니다. 아래 명령은 모두 `deathwish-server` 저장소 루트에서 실행합니다.

## Windows 빌드로 플레이하기

1. .NET 10 SDK와 이번 버전의 `deathwish-client` Windows 빌드를 준비합니다. 직접 빌드할 때는 Unity `6000.3.11f1`의 Build Profiles에서 Windows를 선택하고 `Assets/DeathWishMovement/Scenes/SyncTestScene.unity`를 포함합니다.
2. PowerShell에서 아래 명령 중 빌드 위치에 맞는 **하나**를 실행합니다. 런처는 `.local\ffa-practice-host`에 연습 호스트가 있으면 재사용하고, 처음에는 .NET SDK로 빌드합니다.

   ```powershell
   # 기본 빌드 위치가 .local\ffa-practice-client\deathwish-client.exe일 때
   .\start-ffa-practice.cmd

   # 다른 위치에 빌드했다면 실제 실행 파일 경로 지정
   .\start-ffa-practice.cmd "C:\Builds\DeathWish\deathwish-client.exe"
   ```

3. 호스트 창에 **접속 가능 · 연습 봇 9명**이 표시되면 Unity 플레이어가 자동으로 `127.0.0.1:17781`의 2번 방에 접속합니다. 게임 창에서 **Capture input**을 누르면 이동하고 사격할 수 있습니다.
4. 게임 창을 닫으면 플레이어가 퇴장하고 봇 9명은 남습니다. 다시 플레이하려면 호스트 창의 **게임 입장**을 누릅니다. 봇전 전체를 종료하려면 호스트 창을 닫습니다.

## Unity 에디터에서 플레이하기

Windows 빌드 없이 테스트하려면 새 PowerShell 창에서 다음 명령으로 서버를 실행합니다. 첫 번째 방에는 PhysicsLab, 두 번째 방에는 Atrium을 할당하고 두 번째 방에만 봇을 생성합니다.

```powershell
$env:SERVER_ROOM_COUNT = '2'
$env:SERVER_ROOM_MAPS = 'PhysicsLab,Atrium'
$env:DEATHWISH_PRACTICE_ROOM = '2'
dotnet run --project src/DeathWish.Server -c Release -- 127.0.0.1 17781
```

Unity에서 `SyncTestScene`을 열고 **Play**를 누릅니다. Host는 `127.0.0.1`, Port는 `17781`, Room은 `2`로 입력하고 **Connect and join**을 누릅니다. 접속 후 **Capture input**을 누르면 조작할 수 있습니다. 혼자 입장했을 때 서버 콘솔의 `[Practice]` 줄에는 `bots=9 players=10`이 표시됩니다. 퇴장하면 `players=9`가 됩니다. 서버는 `Ctrl+C`로 종료합니다.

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
