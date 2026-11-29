# 로컬 봇 + EC2 서버 테스트 실행 방법

봇은 로컬 PC에서 실행하고, EC2에는 DeathWish 서버만 배포합니다. 모든 명령은 `deathwish-server` 폴더의 Windows 기본 PowerShell 5.1 또는 PowerShell 7에서 실행합니다. PowerShell 7 설치는 필수가 아닙니다.

## 1. AWS 테스트 실행

```powershell
.\start-aws-test.ps1
```

기본 smoke 테스트는 현재 서버 소스를 Linux용 Release로 빌드해 서울 리전 EC2에 배포하고, 내 PC의 봇 2개를 접속시킵니다. 회차별 서버 결과를 PC에 받은 뒤 PNG·HTML을 생성하고 기본적으로 해당 실행의 스택을 삭제합니다. 최초 설치나 로그인이 필요할 때는 화면에 뜨는 설치 창과 AWS 브라우저 화면을 완료하면 됩니다. [첫 실행과 실패 복구](../../docs/TestQuickStart.md)

```powershell
# 같은 배포에서 이동과 전투 시나리오를 각각 두 번 실행
.\start-aws-test.ps1 -Scenarios .\scenarios\movement.json,.\scenarios\combat.json -Repeat 2

# 연결하지 않고 시나리오 JSON만 검사
.\test.ps1 -Scenario .\scenarios\movement.json -ValidateOnly
```

## 2. 시나리오 직접 변경하기

`scenarios/movement.json` 등을 복사해 원하는 값을 수정합니다. 스키마에 없는 필드나 오타는 실행 전에 거부합니다. 실행 도중 파일 수정은 반영되지 않으며 다음 실행부터 적용됩니다.

```json
{
  "name": "my-test",
  "seed": 42,
  "botCount": 10,
  "roomIds": [2],
  "connectIntervalMs": 200,
  "inputRateHz": 30,
  "requestTimeoutMs": 5000,
  "echoIntervalMs": 1000,
  "phases": [
    { "name": "warmup", "durationSeconds": 10, "behavior": "idle" },
    {
      "name": "move-jump",
      "durationSeconds": 60,
      "behavior": "wander",
      "changeDirectionEveryMs": 1500,
      "jumpIntervalMs": 3000
    },
    {
      "name": "shoot",
      "durationSeconds": 60,
      "behavior": "combat",
      "target": "nearestPlayer",
      "shootIntervalMs": 500
    }
  ]
}
```

| 설정 | 의미 / 제한 |
| --- | --- |
| `botCount` | 로컬 봇 수, 1~10000. 지정된 룸에 균등 배치했을 때 룸당 1024 이하 |
| `roomIds` | 서버에 존재하는 양의 룸 ID 배열, 중복 불가. 봇 ID 순으로 순환 배치 |
| `connectIntervalMs` | 봇 시작 간격, 0~60000ms. 0이면 동시에 접속 시도 |
| `inputRateHz` | 목표 입력 전송 빈도, 1~240Hz. 실제 전송은 로컬 CPU·RTT에 영향받음 |
| `requestTimeoutMs` | 접속+입장 및 각 입력/측정 묶음의 제한 시간, 기본 5000ms |
| `echoIntervalMs` | 봇별 Echo RTT 측정 간격, 기본 1000ms, 100~60000ms |
| `seed` | 봇별 난수 초기화 값. 동일 시드는 행동 선택 재현에 사용하며 결과의 결정론은 보장하지 않음 |
| `phases` | 각 봇이 입장 후 차례로 실행. 전체 봇의 단계 시작을 동기화하지 않음 |
| `durationSeconds` | 단계 길이, 0 초과~86400초. 진행 중인 I/O가 있으면 제한 시간만큼 더 걸릴 수 있음 |
| `behavior` | `idle`, `wander`, `combat`, `reconnect` |
| `changeDirectionEveryMs` | 무작위 이동 방향 변경 간격, 기본 1500ms |
| `jumpIntervalMs` | 점프 간격. 기본 0은 비활성화 |
| `shootIntervalMs` | `combat` 사격 간격, 기본 500ms |
| `target` | `nearestPlayer` 또는 `random`. 팀 정보가 없어 다른 플레이어를 대상으로 함 |
| `reconnectIntervalMs` | `reconnect`의 연결 종료·재접속 간격, 기본 1000ms |

`idle`은 정지 입력과 Echo를 전송하며 스냅숏을 수신합니다. `wander`는 평면에서 무작위 방향으로 이동합니다. `combat`은 이동하면서 스냅숏의 가장 가까운 다른 플레이어 또는 무작위 방향을 조준·사격합니다. 경로 탐색, 벽 회피, 승패 판단은 없습니다. 맵 외곽으로 이동하거나 벽에 걸릴 수 있으므로 실제 게임 AI가 아닌 부하 생성용입니다. `reconnect`는 연결을 끊고 새 클라이언트로 같은 룸에 다시 입장합니다. 예기치 않은 오류는 숨기지 않고 해당 봇을 실패 처리합니다.

현재 서버는 가장 큰 ID의 룸을 PhysicsLab으로 사용합니다. 기본 룸 수 2에서 `roomIds: [2]`가 PhysicsLab입니다. `roomIds: [1,2]`는 평면 맵과 PhysicsLab으로 분산됩니다. 룸 수를 늘렸다면 이 차이를 고려하세요. 접속 제한은 시나리오에 지정된 봇만 계산하므로 이미 접속한 Unity 클라이언트 등의 자리까지 예약하지는 않습니다.

| 기본 파일 | 내용 |
| --- | --- |
| `smoke.json` | 2명, 약 7초, 대기·이동·전투·재접속 빠른 확인 |
| `idle.json` | 10명, 60초 정지 상태 기준값 |
| `movement.json` | 10명, 10초 대기 + 60초 이동·점프 |
| `combat.json` | 10명, 10초 대기 + 60초 이동·사격·점프 |
| `reconnect.json` | 10명, 30초 동안 2초 간격 재접속 |

새 행동 종류는 `mockclient/DeathWish.LoadTest/BotRunner.cs`와 `Scenario.cs`의 검증 규칙을 확장합니다. 기존 수동 MockClient 실행 방식은 그대로 사용할 수 있습니다.

## 3. AWS 계정과 기본 설정

실행 PC에는 .NET SDK 10 이상, .NET 10 런타임, Git과 `tar`가 필요합니다. 처음 Linux x64 서버를 빌드할 때 필요한 런타임 팩은 NuGet에서 받습니다. AWS CLI는 첫 실행에서 확인하고 설치가 필요하면 공식 설치 창을 엽니다.

기존 AWS 자격 증명이 유효하면 바로 사용합니다. `-ProfileName`으로 프로필을 지정할 수 있고, 설정된 SSO 세션이 만료됐을 때는 AWS 브라우저 로그인을 진행합니다. 조직의 IAM Identity Center를 이 PC에 처음 연결한다면 `.\start-aws-test.ps1 -Sso`로 실행하세요. 터미널에 조직의 시작 URL 또는 Issuer URL과 SSO 리전을 입력하고 브라우저에서 승인한 뒤 계정과 역할을 선택합니다.

개인 계정의 첫 콘솔 로그인은 AWS CLI 2.32.0 이상의 `aws login`을 사용합니다. IAM 사용자·역할에는 `SignInLocalDevelopmentAccess` 권한이 필요합니다. [AWS 콘솔 로그인](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sign-in.html) · [IAM Identity Center 설정](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sso.html)

배포 역할은 CloudFormation 스택 관리 및 조회, EC2/VPC 관리, IAM 역할·인스턴스 프로필 관리와 `iam:PassRole`, S3 관리, SSM 파라미터 조회와 Run Command를 수행할 수 있어야 합니다. 조직에서 제한한 작업은 계정 관리자에게 권한을 요청하세요.

`start-aws-test.ps1`은 `infra/ec2/config.json`이 없으면 기본 파일을 만듭니다. 이후 실행에는 이 파일의 값을 사용합니다.

| 설정 | 새 설정의 기본값과 적용 범위 |
| --- | --- |
| `region` | `ap-northeast-2`(서울). 이번 실행에만 바꾸려면 `-Region` 사용 |
| `profile` | 미지정. 기본 AWS 자격 증명을 사용하거나 `-ProfileName`으로 선택 |
| `stackName` | `deathwish-test`. 실행별 식별자를 뒤에 붙여 독립된 스택 생성 |
| `instanceType` | `t3.small`. `t3.medium`, `c7i.large`, `c7i.xlarge`, `c7i.2xlarge` 선택 가능 |
| `allowedCidr` | `auto`. PC의 현재 공인 IPv4 하나에 게임 포트를 허용. 직접 지정 시 IPv4 `/32` 사용 |
| `serverPort`, `roomCount`, `tickRate` | `7777`, `2`, `30` |

EC2·EBS·퍼블릭 IPv4·전송·저장 사용량에 따라 요금이 발생할 수 있습니다. T3 사용 시 장시간 테스트 결과에는 CPU 크레딧의 영향이 포함됩니다.

## 4. 기존 실행을 관리하거나 복구하기

`-KeepStack`을 지정하면 최초 테스트와 수집 후 같은 인스턴스를 계속 사용할 수 있습니다. 이후에는 터미널에 출력된 실행별 `config.json` 경로를 사용하세요. 예시의 `<실행 ID>`를 실제 값으로 바꿉니다.

```powershell
$config = '.\.local\ec2\runs\<실행 ID>\config.json'
.\infra.ps1 status -Config $config
.\infra.ps1 logs -Config $config

# 기존 서버에 봇을 다시 접속시키고 보고서까지 생성
.\pipeline.ps1 -Target ec2 -Config $config -Scenarios .\scenarios\combat.json

# 서버 코드를 수정한 경우 재빌드·재배포 후 테스트
.\pipeline.ps1 -Target ec2 -Config $config -Deploy -Scenarios .\scenarios\smoke.json
```

배포는 전용 VPC·퍼블릭 서브넷·인터넷 게이트웨이·보안 그룹·EC2·IAM 역할·비공개 S3 버킷을 만듭니다. 기본 VPC나 SSH 키 페어를 준비할 필요는 없습니다. 게임 포트는 실행 PC의 IPv4에 열고, 인스턴스 관리는 SSM으로 수행합니다.

EC2에서 Amazon Linux 2023 x64와 systemd가 서버를 실행합니다. 서버 빌드에는 PhysicsLab 맵이 포함됩니다. 배포 시 SHA-256 검증 후 새 릴리스 디렉터리를 적용하며, 재배포하면 기존 서버가 재시작돼 진행 중인 연결이 끊깁니다.

결과 수집에 실패했거나 추가 로그가 필요하면 회수한 뒤 같은 스택을 삭제하세요.

```powershell
.\infra.ps1 collect -Config $config
.\infra.ps1 down -Config $config
```

`down`은 해당 스택의 S3 버킷을 비운 뒤 스택을 삭제합니다. 이미 내려받은 결과는 PC에 보존됩니다. 준비나 수집 실패로 스택이 남으면 비용이 이어질 수 있습니다. CloudFormation 이벤트에서 상태를 확인하고, 수집할 서버가 배포되기 전에 실패했다면 해당 설정으로 `down`을 실행하세요.

## 5. 결과 읽기

단일 명령의 결과는 `test-results/batch-<실행 ID>/run-001/`부터 시작합니다. `report/report.png`가 해당 회차 이미지이고, `client/`에 아래 봇 파일이 저장됩니다. 개별 `test.ps1` 명령으로 봇만 실행하면 `test-results/<UTC 실행시각>/`에 저장합니다.

| 파일 | 내용 |
| --- | --- |
| `scenario.json` | 기본값까지 포함한 실행 당시 설정 |
| `summary.json` | 봇별 성공/실패/취소, 입장 횟수, 입력·점프·사격 수, 전송 주기 누락, 오류 |
| `bots.csv` | UTC, 봇·룸·단계 번호, Echo RTT, 실제 수신 스냅숏 수와 간격, 누적 입력 수 |
| `process.csv` | 1초 간격 로컬 봇 프로세스 CPU·메모리·GC |
| 별도 서버 CSV | Tick·물리·시뮬레이션·스냅숏 처리 시간, 접속 수, CPU·메모리·GC |

`collect` 결과는 `test-results/ec2-<고유 ID>/`에 저장됩니다. 단독 실행은 서버의 기존 측정 CSV, journal 로그와 현재 릴리스 `build.json`을 가져옵니다. `-CollectStartedUtc`와 `-CollectFinishedUtc`를 지정하면 서버에서 해당 UTC 구간의 CSV 행과 로그를 골라 내려받습니다. 수집 대상 폴더는 새 경로를 사용하세요. 다운로드가 중단되면 `.partial-<ID>` 폴더에 받은 파일이 남으며, 수집이 끝난 뒤에만 보고서용 경로가 생깁니다. 여러 배치를 실행할 때 파이프라인은 연결 시 확인한 스택 ARN을 후속 명령과 대조합니다.

- **Tick**: 모든 룸을 한 번 처리한 전체 시간입니다. 30Hz의 시간 예산은 약 33.3ms입니다. `overruns`는 이 시간을 초과한 횟수, `droppedMs`는 따라잡기 한도 때문에 버린 스케줄 시간입니다.
- **physicsStepMsTotal**: 순수 `_physics.Step` 호출의 누적 시간입니다.
- **simulationMsTotal**: 입력 적용·지면 검사·사격 판정·물리 Step·위치/애니메이션 갱신을 포함한 누적 시간입니다. 물리 시간이 포함되므로 두 값을 합산하지 않습니다.
- **lifecycleMsTotal**: 입장/퇴장 처리 누적 시간입니다.
- **snapshotEnqueueMsTotal**: 스냅숏 구성·직렬화·전송 요청의 누적 시간입니다. 실제 네트워크 전송 완료 시간은 아닙니다.
- **누적 시간**은 비교할 구간의 마지막 값에서 시작 값을 빼서 읽습니다. 단계별 누적 시간과 Tick 통계는 모든 룸이 처리를 마친 동일한 Tick 기준입니다. 접속 수, CPU, 메모리는 샘플 시점 값입니다.
- **Echo RTT**는 TCP 요청·응답 시간입니다. 입력이 서버 Tick에서 실제 적용되기까지의 시간은 아닙니다. 기존 프로토콜을 재사용해 패킷 형식 변경은 없습니다.
- 스냅숏 간격은 수신 처리 시 단조 시계로 측정하며 첫 스냅숏은 0ms입니다. 재접속 시 스냅숏 카운터와 간격이 초기화됩니다. CSV는 Echo 주기마다 해당 시점의 값을 기록합니다.
- **cpuPercentOneCore**는 CPU 코어 하나를 100%로 계산하여 여러 코어 사용 시 100%를 넘을 수 있습니다. GC 횟수는 프로세스 누적값입니다.
- **missedInputPeriods**가 증가하면 로컬 CPU, Echo 대기 또는 I/O 지연 때문에 목표 입력 주기를 놓친 것입니다. 밀린 입력을 한꺼번에 보내지 않고 건너뜁니다. 서버 한계와 로컬 봇 한계를 함께 확인하세요.

서버 계측은 `SERVER_METRICS_PATH` **프로세스 환경변수**로 CSV 기록을 활성화합니다(`.env` 로더 항목은 아닙니다). 기존 파일을 지정하면 덮어쓰지 않고 시작 실패로 처리합니다. EC2에서는 시작할 때마다 고유 파일을 자동 생성합니다. 강제 종료·디스크 장애를 제외하고 CSV 기록 오류는 서버 오류로 전파됩니다.

봇 종료 코드: `0` 전체 성공, `1` 설정/실행 오류 또는 봇 실패, `130` 사용자 취소. 한 봇이 실패해도 다른 봇은 계속 실행합니다. 성공은 시나리오 실행 완료를 뜻하며 사격 명중이나 프레임 성능 기준 통과를 보장하지 않습니다.

## 6. 검증 명령과 문제 해결

```powershell
./tests/Test-Ec2Scripts.ps1

dotnet build tests/DeathWish.LoadTests -m:1 -nr:false -p:UseSharedCompilation=false
dotnet run --project tests/DeathWish.LoadTests --no-build

dotnet build tests/DeathWish.ConnectionTests -m:1 -nr:false -p:UseSharedCompilation=false
dotnet run --project tests/DeathWish.ConnectionTests --no-build
```

`Test-Ec2Scripts.ps1`은 AWS와 빌드 명령을 가짜 응답으로 대체해 스크립트의 인자 전달·파일 생성·명령 순서를 검증하며 실제 AWS에 접근하지 않습니다. .NET 통합 테스트는 두 봇의 실제 TCP 연결, 4가지 행동, 재접속, 잘못된 룸 거부, 취소, 서버 CSV 및 정상 종료를 확인하도록 작성했습니다. 실행 환경에서 로컬 TCP가 차단되면 SKIP과 종료 코드 2로 표시하며 통합 성공으로 간주하지 않습니다.

| 증상 | 확인 방법 |
| --- | --- |
| AWS CLI 설치를 취소함 | 준비되면 `.\start-aws-test.ps1` 재실행 |
| 인증 만료 | `.\start-aws-test.ps1` 재실행. 사용할 SSO 프로필이 있다면 `-ProfileName` 지정 |
| NuGet 복원 실패 | NuGet 접근 확인. Linux 런타임 팩은 처음 배포할 때 다운로드 필요 |
| EC2가 SSM에 등록되지 않음 | EC2 역할, 인터넷 경로, SSM 상태와 cloud-init 로그 확인 |
| 서버 배포 후 연결 실패 | `status`, `logs`, PC 공인 IP와 allowedCidr, 포트 일치 여부 확인 |
| 룸 입장 실패 | `roomIds`가 서버 `roomCount` 범위 안인지 확인 |
| build 오류 없이 실패 | 단일 MSBuild 노드 옵션 사용. 제공 스크립트는 해당 옵션 포함 |
| Linux 배포 명령 실패 | SSM Command history의 출력 확인. 실패한 배포를 성공으로 기록하지 않음 |

공식 참고: [AWS CLI 설치](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), [SSO 설정](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sso.html), [SSM Run Command](https://docs.aws.amazon.com/systems-manager/latest/userguide/walkthrough-cli.html).

검증 상태: 로컬 검증 결과는 [2026-11-28 개발 로그](../../docs/devlog/2026-11-28.md)에 기록합니다. 실제 AWS 배포·삭제 검증과 비용/수용량 측정은 별도입니다.
