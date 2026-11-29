# DeathWish AWS 테스트 실행 가이드

## 1. 첫 테스트

서버는 AWS EC2에서, 봇은 내 Windows PC에서 실행합니다. Windows 기본 PowerShell 5.1 또는 PowerShell 7에서 아래 명령을 실행하세요.

```powershell
cd C:\Users\gunwo\Projects\DeathWish\deathwish-server
.\start-aws-test.ps1
```

첫 배포에는 .NET SDK 10 이상, .NET 10 런타임, Git, `tar`, 인터넷 연결과 테스트 자원을 생성할 수 있는 AWS 계정이 필요합니다. 서버 빌드에 필요한 Linux 런타임 팩은 PC의 NuGet 캐시에 없으면 다운로드합니다.

| PC의 현재 상태 | 첫 실행에서 할 일 |
| --- | --- |
| AWS CLI가 없거나 업데이트가 필요한 경우 | 공식 AWS CLI 설치 창에서 설치를 완료합니다. Windows가 관리자 승인을 요청하면 승인합니다. |
| 개인 AWS 계정으로 처음 실행 | 열린 브라우저에서 테스트 계정과 역할을 확인하고 로그인합니다. 계정에 설정된 MFA 또는 접속 허용 요청을 완료하면 PowerShell에서 실행이 이어집니다. 브라우저가 열리지 않으면 AWS CLI가 터미널에 표시한 로그인 URL을 같은 PC에서 엽니다. |
| 이미 AWS CLI 인증이 유효한 경우 | 현재 자격 증명을 사용해 진행합니다. 특정 프로필을 선택하려면 `-ProfileName 이름`을 지정합니다. |
| 조직에서 IAM Identity Center(SSO)를 쓰며 PC에 프로필이 없는 경우 | 처음부터 `.\start-aws-test.ps1 -Sso`로 실행합니다. 터미널에서 조직의 시작 URL(또는 Issuer URL)과 SSO 리전을 입력하고 브라우저 인증을 마친 뒤 허용된 계정·역할을 선택합니다. |
| 기존 IAM Identity Center(SSO) 프로필의 세션이 만료된 경우 | 사용할 프로필로 실행하고 열린 브라우저에서 조직 계정으로 로그인합니다. |

IAM 사용자·역할로 개인 콘솔 로그인을 사용하려면 `SignInLocalDevelopmentAccess` 권한이 필요합니다. 배포에는 CloudFormation, EC2·VPC, IAM 역할과 `iam:PassRole`, S3, Systems Manager 관련 권한도 필요합니다. 조직 계정에서 거부되면 오류에 표시된 작업과 역할을 관리자에게 전달하세요. [AWS 콘솔 로그인 안내](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sign-in.html)

최초 실행은 `infra/ec2/config.json`을 자동으로 준비합니다. 새 설정의 기본값은 서울(`ap-northeast-2`), `t3.small`, 게임 포트 `7777`, 2개 룸, 30Hz입니다. 실행마다 독립된 CloudFormation 스택을 만들고 게임 포트 접근을 내 PC의 공인 IPv4 하나로 제한합니다.

1. 봇을 빌드하고 시나리오를 검사한 뒤 실제 서버를 Linux용 Release로 빌드합니다.
2. EC2와 전용 네트워크를 만들고 서버를 배포합니다.
3. 로컬 봇 2개가 EC2에 접속해 대기·이동·점프·사격·재접속을 약 7초간 수행합니다. 빌드와 AWS 자원 생성·삭제 시간은 별도로 걸립니다.
4. 서버 측 CSV와 로그를 PC로 수집하고 PNG와 HTML을 생성합니다. 기본 설정에서는 수집이 끝난 스택을 삭제합니다.

테스트에는 EC2·EBS·퍼블릭 IPv4 등의 비용이 발생할 수 있습니다. 실행 직후 `$LASTEXITCODE`가 `0`이면 전체 절차가 완료됐습니다. 봇의 성공·실패는 실행별 `client/summary.json`에서 확인하세요.

## 2. 시나리오를 바꿔 반복 실행

```powershell
# 이동과 전투를 한 EC2에서 각각 3번 실행
.\start-aws-test.ps1 -Scenarios .\scenarios\movement.json,.\scenarios\combat.json -Repeat 3

# 이 실행에 적용할 AWS 프로필과 리전 지정
.\start-aws-test.ps1 -ProfileName deathwish -Region ap-northeast-2
```

자신의 시나리오를 만들 때는 기존 JSON을 복사해 편집하세요. `botCount`로 봇 수, `roomIds`로 룸, `inputRateHz`로 입력 빈도, `phases`로 행동 순서와 시간을 정합니다.

```powershell
Copy-Item .\scenarios\movement.json .\scenarios\my-test.json
notepad .\scenarios\my-test.json
.\start-aws-test.ps1 -Scenarios .\scenarios\my-test.json
```

기본 시나리오는 `smoke`(2명), `idle`(정지), `movement`(이동·점프), `combat`(이동·사격), `reconnect`(반복 재접속)입니다. [시나리오 필드와 범위](../infra/ec2/README.md)

## 3. 결과 확인

터미널 마지막의 `Batch results` 경로에서 `index.html`을 열고 원하는 회차를 선택하세요. 아래 파일은 `test-results/batch-<실행 ID>/` 기준입니다.

| 파일 | 확인할 내용 |
| --- | --- |
| `run-001/report/report.png` | 해당 회차의 그래프 이미지 한 장. 회차마다 별도 PNG가 생깁니다. |
| `run-001/report/index.html` | 그래프, 누락된 데이터, 봇 오류 |
| `run-001/client/summary.json` | 봇별 성공·실패, 입력·점프·사격·재접속 횟수 |
| `run-001/client/bots.csv` | RTT와 스냅숏 수신 간격 |
| `run-001/server/` | 해당 실행 구간의 서버 CSV, journal 로그와 배포 빌드 정보 |
| `run-001/pipeline.json` | 대상 EC2, 테스트 시각, 테스트·수집·보고서 오류 |

`NO MEASURED DATA`는 해당 구간에 측정값이 없었다는 뜻입니다. 실패한 테스트에도 보고서가 생성될 수 있습니다. [그래프와 지표 해석](LoadTestReports.md)

## 4. EC2 유지와 실패 복구

같은 서버를 더 사용하려면 `.\start-aws-test.ps1 -KeepStack`으로 시작하세요. 이후 같은 서버를 대상으로 할 때는 첫 실행이 출력한 **실행별 설정 경로**(`.local/ec2/runs/<실행 ID>/config.json`)를 사용합니다. `start-aws-test.ps1`을 새로 실행하면 새 스택이 생깁니다.

아래 첫 줄에서 예시 경로를 당시 출력된 실제 경로로 바꾸세요.

```powershell
$config = '.\.local\ec2\runs\<실행 ID>\config.json'
.\pipeline.ps1 -Target ec2 -Config $config -Scenarios .\scenarios\movement.json -Repeat 2
```

배포 또는 결과 수집이 실패하면 스택이 남을 수 있습니다. 배치 폴더의 `batch-error.txt`, `cleanup-error.txt`, 회차별 `pipeline.json`을 확인하세요. 서버가 배포돼 있고 받아야 할 로그가 있다면 먼저 수집하세요.

```powershell
.\infra.ps1 collect -Config $config
```

필요한 결과가 PC에 저장됐거나 배포 전에 실패해 회수할 결과가 없다면, **같은 실행 설정**으로 스택을 삭제하세요. 유지된 스택은 삭제할 때까지 비용이 발생할 수 있습니다.

```powershell
.\infra.ps1 down -Config $config
```

삭제가 실패하면 CloudFormation의 해당 스택 **이벤트**에서 `DELETE_FAILED` 원인을 확인하세요. 세부 배포 흐름과 진단 명령은 [EC2 운영 문서](../infra/ec2/README.md)에 있습니다.

## 5. 문제 해결

| 증상 | 확인 방법 |
| --- | --- |
| AWS 인증 또는 설치를 취소함 | 준비되면 같은 명령을 다시 실행합니다. |
| 이전 실행에서 스킬 설치·MCP 설정 뒤 `WinError 2`, `exit 255` 발생 | AWS CLI가 로그인 프로필을 이미 저장했을 수 있습니다. 이전에 선택한 프로필이 `deathwish-test`라면 `.\start-aws-test.ps1 -ProfileName deathwish-test`로 재시도하세요. 실행기는 해당 프로필을 STS로 확인한 후 배포합니다. 현재 실행기는 로그인할 때 선택형 Agent Toolkit 설정을 건너뜁니다. |
| SSO 시작 URL이나 리전을 모름 | 조직의 AWS 액세스 포털이나 관리자에게 확인하고 `.\start-aws-test.ps1 -Sso`를 다시 실행합니다. SSO 리전은 조직의 사용자 디렉터리가 있는 리전입니다. [AWS SSO 설정](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sso.html) |
| 로그인 후 `AccessDenied` | 오류가 난 작업, 선택된 AWS 계정과 IAM 역할의 배포 권한을 확인합니다. |
| NuGet 복원 오류 | PC에서 `api.nuget.org`에 접근 가능한지 확인합니다. |
| 서버 접속 실패 | 해당 실행 설정으로 `.\infra.ps1 status -Config $config`, `.\infra.ps1 logs -Config $config`를 실행하고 PC 공인 IP, 보안 그룹, 포트를 확인합니다. |

AWS를 사용하지 않고 PC에서만 확인할 때는 `.\start-local-test.ps1`을 실행합니다. 기본 로컬 포트는 `17779`입니다.

## 검증 범위

2026년 11월 28일 서울 EC2에서 기본 smoke 시나리오를 실행해 로컬 봇 2개 완료, 서버 로그·CSV 수집, PNG·HTML 생성을 확인했습니다. 설치·인증 취소와 정리 실패 분기는 모의 응답으로 검증했습니다. [실측 기록](devlog/2026-11-28.md#서울-ec2-smoke-실측)
