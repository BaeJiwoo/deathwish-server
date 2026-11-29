# DeathWish | 멀티플레이 슈팅 게임 서버 개발

Unity에 보이는 경사로를 서버에서도 오를 수 있어야 하고, 플레이어가 두 발을 쏘면 상대 화면에서도 두 번의 발사가 보여야 합니다. DeathWish에서 저는 **이동과 명중을 확정하는 서버**, 그리고 **그 결과를 Unity 없이도 재현할 수 있는 콘솔 테스트 클라이언트(MockClient)**를 개발했습니다.

| 항목 | 내용 |
| --- | --- |
| 프로젝트 | 개인 프로젝트 · 2026.11 ~ 진행 중 · 5대5 팀 데스매치 목표 |
| 담당 범위 | 룸별 물리 시뮬레이션, Blender 맵 변환, 이동·사격 프로토콜, Unity 연동과 자동 테스트 |
| 주요 기술 | C# · .NET · DotNetty/TCP · BepuPhysics · Unity · Blender/Python |

![로컬 TCP 서버에 연결한 Unity에서 원격 캐릭터가 조준을 유지하며 이동하고 발사하는 장면](media/shooter-aim-walk.gif)

*2026.11.26 실제 연결 시연. 화면에 보이는 것은 같은 룸에 접속한 상대 캐릭터입니다. 보행과 반동의 원본 모션은 ShooterPack을 사용했습니다. 제가 구현한 부분은 서버에서 이동·조준 상태와 발사 시각을 전달하고 Unity가 그 상태에 맞춰 재생하는 경로입니다.*

## 01. 평지에서 잘 걷던 캐릭터가 경사로 첫 면에 멈췄습니다

**문제.** Blender에서 만든 맵을 서버와 Unity가 같은 형상으로 읽도록, 오브젝트의 월드 변환과 단위를 적용한 뒤 정점과 삼각형을 JSON으로 내보냈습니다. 서버에서 확인한 고리 중앙은 비어 있었고 발판의 구멍으로도 떨어질 수 있었습니다. 그런데 실제 이동 패킷을 넣어 보니 캐릭터가 경사로 초입 **Z = 18.325 m**에서 멈췄습니다. 맵 형상을 올바르게 읽는 것과 캐릭터가 그 위를 걸을 수 있는 것은 별개의 검증 과제였습니다.

**판단과 수정.** 경사면에 처음 닿는 부분은 상자형 플레이어 충돌체의 수직 앞면이었습니다. 맵을 수정하면 다른 경사로에서도 같은 문제가 남습니다. 그래서 캐릭터의 전체 폭과 높이를 유지하면서 **발바닥 가장자리를 8 cm 안으로 들이고, 바닥에서 3 cm 높이까지 비스듬한 면**을 만들었습니다.

![경사로 입구에서 수직 앞면이 걸리는 원인과 발끝을 비스듬하게 바꾼 충돌체 단면 비교](media/portfolio-ramp-fix.png)

**검증.** 30 Hz 인프로세스 서버에 입장·이동 패킷을 넣고, 경사로를 오르내릴 때 매 틱의 전진량과 발 높이를 검사했습니다. 수정한 캐릭터는 이음새를 지나 **높이 6 m 발판**에 올라 정지한 뒤 평지까지 복귀했습니다. 같은 충돌체로 발판 구멍에 들어가면 아래 바닥까지 떨어지고, 벽에 비스듬히 접근하면 벽을 따라 이동하는지도 회귀 검사에 포함했습니다.

[맵 변환 코드](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/tools/physics_lab/export_map.py#L11) · [플레이어 충돌체 생성](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/src/DeathWish.Server/Physics/PlayerPhysicsSimulation.cs#L140) · [경사로 왕복 테스트](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/tests/DeathWish.ConnectionTests/PhysicsLabTraversalTests.cs#L7)

## 02. 위치는 최신 값으로 바꾸되, 연속 두 발은 두 번 전달합니다

**설계 문제.** 서버는 0.1초마다 위치와 보행 상태를 스냅숏으로 보냅니다. 연결이 느릴 때 아직 전송을 시작하지 않은 위치가 여러 개 쌓이면 가장 최근 위치 하나로 교체할 수 있습니다. 하지만 발사를 스냅숏의 ‘발사 중’ 값 하나에 담으면, 두 번 쏴도 그 사이의 값을 덮어써 관찰자가 발사 횟수를 구분할 수 없습니다. 두 메시지가 같은 TCP 연결을 쓰더라도 서버의 전송 대기열에서 지켜야 할 조건은 달랐습니다.

**구현.** 세션마다 위치 스냅숏은 교체 가능한 슬롯 한 칸에 두고, 발사 이벤트는 발생한 순서대로 별도 큐에 넣었습니다. 사수는 클릭 즉시 반동을 재생하고 서버에서 **무엇에 어디서 맞았는지**를 받습니다. 같은 룸에서 발사를 구독한 다른 클라이언트는 **누가 언제 쐈는지**를 받아 그 캐릭터의 반동을 재생합니다. 사수를 이벤트 수신자에서 제외해 자기 화면에서 반동이 두 번 재생되는 것도 막았습니다.

![전송 대기 중인 위치 스냅숏은 최신 값 하나로 바뀌고 연속 발사 이벤트 두 개는 순서대로 남는 과정](media/portfolio-shot-queue.png)

**검증.** MockClient로 첫 광선은 바닥을 향해, 두 번째 광선은 위로 보냈습니다. 사수가 받아야 할 결과는 ‘지형 명중, 빗나감’ 두 건입니다. 같은 룸의 관찰자는 두 건 모두 사수 ID와 서로 다른 서버 시각을 가진 발사로 받아야 합니다. 11월 26일 로컬 TCP 검증에서 이 순서가 유지됐고, 다른 룸의 관찰자와 발사 이후에 입장한 플레이어는 해당 이벤트를 받지 않았습니다. Unity와 MockClient는 같은 프로토콜·연결 DLL을 사용하므로 이 검사를 콘솔에서 반복할 수 있습니다.

[세션의 스냅숏 교체와 전송 큐](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/src/DeathWish.Server/ClientSession.cs#L57) · [발사 이벤트 수신자 선택](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/src/DeathWish.Server/GameWorld.cs#L366) · [명중과 빗나감을 연속 전송하는 TCP 테스트](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/tests/DeathWish.ConnectionTests/AnimationProtocolTests.cs#L295)

## 검증 범위와 다음 개발

**11월 27일 재검증.** 서버·공유 프로토콜·MockClient.Core·테스트 프로젝트와 Unity 연동 컴파일 검사가 경고·오류 없이 Release 빌드를 통과했습니다. 맵 검사에서는 충돌 메시 7개와 삼각형 1,202개를 확인했고, 서버 회귀 검사에서는 경사로 왕복과 두 플레이어 사이의 명중 판정을 재현했습니다. 실제 소켓을 여는 TCP 검사는 이날 실행 환경의 연결 제한으로 건너뛰었습니다. 위의 연속 발사 결과는 11월 26일 실행 기록입니다. [물리 맵 검증 코드](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/tools/physics_lab/verify_map.py) · [TCP·Unity 검증 기록](https://github.com/BaeJiwoo/deathwish-server/blob/5e414b67dfc23a5f01e162ca28721f9c0dd2db2c/docs/devlog/2026-11-26.md)

**다음 개발 목표는 두 명의 교전에서 한 팀이 정확히 1점을 얻는 것입니다.** 현재 서버는 플레이어 전체 충돌체에 대한 명중 결과를 문자열로 돌려줍니다. 다음 단계에서는 발사 ID·대상 ID·피해량을 가진 결과로 바꾸고, 서버에서 대상의 HP가 0이 되는 순간 사망과 팀 점수를 함께 갱신할 계획입니다. 같은 발사 ID를 두 번 처리해도 피해와 득점이 한 번만 반영되는지를 완료 기준으로 삼겠습니다.

