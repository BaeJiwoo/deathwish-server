# DeathWish

## 개발 로드맵

[로드맵 보기](docs/Roadmap.md) · [체크 가능한 시각적 로드맵](docs/DeathWish-Roadmap.html)

로드맵 문서는 GitHub에서도 바로 읽을 수 있습니다. 체크 가능한 HTML은 파일을 내려받아 브라우저에서 열면 작업 체크에 따라 단계별 진행률이 바뀌고, 현재 로드맵을 PNG로 저장할 수 있습니다. GitHub의 파일 보기 화면에서는 HTML이 실행되지 않습니다.

## 개발 도구

| 기능 | 어디서 시작하나 | 기능을 수정할 때 보는 문서 |
| --- | --- | --- |
| 9봇 개인전 | Windows에서 `start-ffa-practice.cmd` 실행 후 게임의 **매치 시작** 선택 | [봇전 실행, K/D/A 집계와 자동 검증](docs/BotPractice.md) |
| 부하 테스트 | 로컬은 `start-local-test.ps1`, EC2는 `start-aws-test.ps1` | [시나리오 → 봇 → 서버 계측 → 보고서](features/load-testing/README.md) |
| 사용자 맵 리소스 생성 | `maps/input/`에 .blend를 넣고 `python features/map-generation/build_maps.py` 실행 | [원본 → JSON 리소스 → 서버와 Unity](features/map-generation/README.md) |

## AWS에서 테스트하기

`deathwish-server` 폴더에서 Windows PowerShell 5.1 또는 PowerShell 7을 열고 실행하세요.

```powershell
.\start-aws-test.ps1
```

AWS CLI가 없으면 설치 창이 열립니다. 유효한 AWS 인증이 없으면 기본 브라우저에서 테스트 계정으로 로그인하세요. 조직의 IAM Identity Center(SSO)를 이 PC에 처음 설정한다면 `.\start-aws-test.ps1 -Sso`로 시작하세요. 설치·로그인을 마치면 서버를 Release로 빌드해 EC2에 배포하고, 내 PC의 봇 2개로 이동·점프·사격·재접속을 테스트합니다. 새 설정의 기본 리전은 서울입니다.

각 실행의 PNG와 HTML은 `test-results/batch-*/run-*/report/`에 저장합니다. 모든 회차의 서버 결과를 내려받으면 기본적으로 테스트 스택을 삭제합니다. EC2 사용료가 발생하며, 수집 실패로 스택이 남은 경우에는 복구 후 정리해야 합니다.

```powershell
# 전투 시나리오를 같은 EC2에서 세 번 실행
.\start-aws-test.ps1 -Scenarios .\scenarios\combat.json -Repeat 3
```

계정 권한, 결과 확인, 실패 복구 방법은 [테스트 실행 가이드](docs/TestQuickStart.md)에 있습니다. [EC2 설정과 시나리오 명세](infra/ec2/README.md) · [보고서 읽는 법](docs/LoadTestReports.md)

**Server-Authoritative 방식의 FPS 데스매치 게임 서버 개발 프로젝트입니다.**

이 저장소에서는 C# 게임 서버를 개발합니다. Unity PC 클라이언트([BaeJiwoo/deathwish-client](https://github.com/BaeJiwoo/deathwish-client))는 별도 저장소에서 개발하며, 바이너리 패킷 명세에 따라 서버와 통신합니다.

오버워치와 같은 하이퍼 슈팅 게임의 서버를 직접 구현하고자 시작했습니다. 서버가 게임 상태와 전투 결과를 판정하는 구조를 구축하고, 매치메이킹과 게임 플레이 데이터 수집까지 구현하는 것을 목표로 합니다.

## AR 조준·보행·사격 테스트

![원격 Bob의 AR 사격과 이동 중 반동을 보여 주는 Unity 테스트](docs/media/shooter-aim-walk.gif)

로컬 TCP 서버에 접속한 Unity에서 원격 Bob을 촬영했습니다. Bob은 에셋 저장소의 AR 소총을 오른손으로 쥐고 왼손으로 앞부분을 받칩니다. 제자리에서 시선을 옮기거나 옆으로 이동해도 총구는 카메라 방향을 따릅니다. 좌클릭하면 ShooterPack의 `idle aiming.fbx` 상체 자세에 짧은 반동을 합성합니다. 같은 방의 다른 플레이어에게도 발사가 보이고, 하체는 서버의 보행 주기로 `walk forward.fbx`를 계속 재생합니다.

## 프로젝트 개요

| 항목 | 내용 |
| --- | --- |
| 장르 | FPS 데스매치 |
| 목표 플랫폼 | PC |
| 초기 서버 기술 스택 | C#, .NET, DotNetty, TCP |
| 서버 실행 환경 | Windows, Linux |
| 연동 클라이언트 | Unity PC 클라이언트, 별도 프로젝트 |
| 향후 검토 기술 | ASP.NET Core, MySQL, Redis |
| 프로젝트 목표 | Server-Authoritative 슈팅 게임 시스템 구축 |
| 프로젝트 링크 | [BaeJiwoo/DeathWish](https://github.com/BaeJiwoo/DeathWish) |

## 서버 실행

.NET 10 SDK가 필요합니다. 서버의 기본 주소는 `127.0.0.1:7777`입니다. 아래 예제는 Unity 메인 메뉴의 초기 설정인 `127.0.0.1:17779`로 서버를 시작합니다.

```powershell
$env:SERVER_ROOM_COUNT = '2'
dotnet run --project src/DeathWish.Server -- 127.0.0.1 17779
```

[server.yaml](server.yaml)을 부팅 시 읽어 방 개수와 랜덤 맵 후보를 정합니다. 각 방은 후보 중 하나를 독립적으로 선택하며 서버를 재시작할 때 다시 선택합니다. `server.tickRate: 60` 또는 프로세스 환경변수 `SERVER_TICK_RATE=60`을 설정하면 목표 틱 레이트가 60Hz로 바뀝니다. 실행 인자와 환경변수가 YAML보다 우선하며, 기존 `.env`는 YAML이 없을 때만 사용합니다. 자세한 설정과 `--config` 사용법은 [실행 문서](docs/Protocol.md#run)를 참조합니다.

`Ctrl+C`로 서버를 종료합니다. 잘못된 인자나 포트 바인딩 실패는 표준 오류에 출력되며 종료 코드는 1입니다.

## 개발 진행

Unity 클라이언트는 Bob이 보이는 메인 화면에서 **매치 시작**을 누르면 TCP로 연결합니다. 서버는 먼저 번호가 낮은 일반 방부터 빈자리를 찾고, 일반 방이 모두 찼으면 연습 방의 빈자리도 확인합니다. 방마다 봇·플레이어·입장 예약을 합쳐 최대 10자리입니다. 모든 방이 가득 차면 클라이언트에 결과를 반환해 메인 화면에서 다시 시도할 수 있습니다. [서버 테스트 가이드](docs/Testing.md)

단계별 구현 항목과 리뷰 기준은 [구현 계획](docs/ImplementationPlan.md), 코딩 규칙은 [AGENTS.md](AGENTS.md)에 기록합니다. 각 단계를 구현·검증한 뒤 코드 리뷰를 거쳐 다음 단계로 진행합니다.

장기 개발 목표는 다음과 같습니다.

- **서버 권한 기반 전투:** 서버가 이동, 사격, 피격 등 주요 게임 상태와 전투 결과를 판정하는 시스템 구축
- **매치메이킹:** 플레이어의 매치 참가 요청부터 게임 서버 입장까지 이어지는 시스템 구현
- **플레이 데이터 수집 및 추적:** 게임 플레이 기록을 수집하고, 향후 데이터 분석 파이프라인으로 확장

## Unity와 MockClient로 같은 방에 접속하기

위 서버가 실행 중이면 저장소 루트에서 **두 번째 PowerShell 창**을 열고 다음 명령을 실행합니다.

```powershell
.\mockclient\Start-MockClient.ps1 -Port 17779
```

다른 접속자가 없는 일반 서버에서 테스트합니다. 새로 열린 MockClient 콘솔에 다음 두 줄을 입력해 1번 방에 입장합니다.

```text
/join 1
/wasd
```

클라이언트 프로젝트의 `Assets/DeathWishMovement/Scenes/MainMenu.unity`를 열고 **Play → 매치 시작**을 누릅니다. 기본 서버 주소는 `127.0.0.1:17779`입니다. 이 예제에서는 1번 방에 자리가 있어 Unity도 같은 방으로 배정됩니다. MockClient에서 WASD로 움직이면 Unity에서 상대 이동을 볼 수 있습니다.

게임에서 **Esc → 메인 화면으로**를 선택하면 퇴장합니다. 서버 저장소의 설치기로 별도의 Unity 프로젝트에 구성한 진단용 씬의 접속 절차는 [Unity 연동 가이드](integrations/Unity/README.md)에 있습니다.

추가 실행 방법과 문제 해결은 [서버 테스트 가이드](docs/Testing.md)와 [Unity 연동 가이드](integrations/Unity/README.md)를 참고하세요. Unity에서 `Char: 65279` 오류가 발생하면 에디터를 닫고 `integrations/Unity/Install.ps1`을 다시 실행하세요.
