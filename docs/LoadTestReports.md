# 반복 테스트와 이미지 보고서

Windows 기본 PowerShell 5.1과 PowerShell 7에서 실행할 수 있습니다. 서버는 EC2에 배포하고, 내 PC에서 봇을 돌려 각 회차의 PNG와 HTML을 생성합니다.

## 자주 실행하는 명령

```powershell
# 첫 테스트. AWS CLI 설치와 브라우저 로그인도 필요한 경우 이 명령에서 진행합니다.
.\start-aws-test.ps1

# 같은 서버에서 이동과 전투 시나리오를 각각 세 번 측정
.\start-aws-test.ps1 -Scenarios .\scenarios\movement.json,.\scenarios\combat.json -Repeat 3
```

빌드와 배포는 배치당 한 번, 봇 실행·서버 데이터 수집·보고서 생성은 시나리오와 회차마다 수행합니다. 봇 테스트에 실패해도 수집과 보고서 작성을 시도합니다. 기본적으로 모든 회차의 서버 결과를 내려받은 뒤 해당 테스트 스택을 삭제합니다.

**같은 EC2에서 다음 테스트까지 진행하려면** 첫 명령에 `-KeepStack`을 붙이세요. 이어서 배포할 필요가 없는 테스트는 다음처럼 실행합니다. `$config`에는 최초 명령이 터미널에 표시한 실행별 설정 경로를 넣으세요.

```powershell
$config = '.\.local\ec2\runs\<실행 ID>\config.json'
.\pipeline.ps1 -Target ec2 -Config $config -Scenarios .\scenarios\idle.json
```

`pipeline.ps1`을 직접 사용하면 지정한 기존 스택을 유지합니다. 마지막 테스트에 `-Cleanup`을 붙이면 결과 수집 후 해당 스택까지 삭제합니다. 준비 또는 수집 실패로 스택이 남았으면 배치 폴더의 `cleanup-error.txt`를 읽고 같은 실행 설정으로 복구하세요. 남은 스택에는 비용이 발생할 수 있습니다. [결과 복구와 정리 명령](TestQuickStart.md)

PC에서만 실행하려면 `.\start-local-test.ps1`을 사용하세요. 기본값은 포트 `17779`, 룸 2개, 30Hz, smoke 시나리오입니다. 서버 계측 주기는 1초입니다.

## 만들어지는 파일

`test-results/batch-<UTC시각>-<고유값>/` 아래에 저장합니다. 반복 실행마다 새 배치가 만들어져 이전 결과를 보존합니다.

| 경로 | 용도 |
| --- | --- |
| `index.html` | 배치 내 모든 실행 보고서 링크 |
| `runs.json` | 실행 순서, 시나리오, 회차, 종료 코드, 파이프라인 오류 |
| `run-001/client/` | 봇 원본 CSV, 시나리오, 결과 요약 |
| `run-001/server/` | EC2 서버 CSV·로그·빌드 정보 |
| `run-001/pipeline.json` | 실행 시각, 대상, 단계별 실패 정보 |
| `run-001/report/report.png` | 공유·PPT 삽입용 1600×1780 이미지 |
| `run-001/report/index.html` | 이미지, 누락 안내, 오류 목록, 이전 결과 비교 표 |
| `run-001/report/metrics.json` | 보고서에서 계산한 수치와 데이터 출처 |

이미지에는 RTT, 스냅숏 수신 간격, 서버 Tick, 로컬/서버 CPU, 메모리, 서버 처리 비용의 6개 그래프가 들어갑니다. PNG는 한 장으로 묶고 상세 오류·비교표는 HTML에 표시합니다. 생성 후 브라우저나 파일 탐색기에서 해당 파일을 열면 됩니다.

## 이전 실행과 비교하기

기준 실행 디렉터리를 직접 선택합니다. 자동으로 임의의 이전 실행을 고르지 않습니다.

```powershell
./pipeline.ps1 -Target ec2 -Config $config -Scenarios ./scenarios/movement.json `
  -BaselineDirectory ./test-results/batch-이전실행/run-001
```

HTML에서 봇 수, 실패 수, RTT p95, 샘플 Tick p95 등을 나란히 표시합니다. 시나리오 파일 해시나 Tick 설정이 다르면 비교 조건 차이를 안내합니다. 서버 사양, 네트워크 환경, 빌드 버전까지 동일하다고 보장하지 않으므로 자동 개선/회귀 판정은 하지 않습니다.

보고서만 다시 생성할 수도 있습니다.

```powershell
./report.ps1 -RunDirectory ./test-results/batch-실행/run-001

# 예전 test.ps1 결과 폴더도 지원합니다.
./report.ps1 -RunDirectory ./test-results/예전실행 `
  -ServerMetrics ./test-results/서버CSV폴더 -TickRate 30
```

이번 버전부터 각 회차의 `pipeline.json`에 Tick 설정과 로컬 서버 CSV 경로가 저장됩니다. `report.ps1 -RunDirectory ...`는 이 설정을 사용해 보고서를 재생성합니다. CSV를 옮겼거나 이전 버전의 결과라면 `-ServerMetrics`와 `-TickRate`를 직접 지정하세요. 원본이 없으면 보고서에 누락을 표시합니다.

## 수치 해석과 제한

- 보고서에는 실제로 읽은 데이터만 그립니다. 서버 수집 실패, 통신 실패, 너무 짧은 실행으로 샘플이 없으면 `NO MEASURED DATA`로 표시합니다.
- RTT와 스냅숏 그래프는 1초 구간별 봇 샘플의 p95입니다. 요약 RTT p95는 실행 전체의 실제 Echo 샘플에서 계산합니다. 첫 스냅숏의 0ms 간격은 그래프에서 제외합니다.
- Tick 그래프와 p95는 1초마다 관찰한 마지막 Tick을 기준으로 합니다. 모든 Tick의 p95 또는 순간 최악 Tick을 뜻하지 않습니다. 기존 원본 CSV의 누적 maxTickMs·overruns도 함께 확인하세요.
- 서버 처리 비용은 같은 서버 CSV의 연속 누적값 차이를 경과 시간으로 나눈 ms/초입니다. 물리 Step, 물리를 뺀 나머지 시뮬레이션, 스냅숏 전송 요청 비용을 별도로 표시합니다. 서버 재시작 파일 사이의 누적값을 빼지 않습니다.
- CPU는 코어 하나=100%이며 여러 코어를 사용하면 100%를 넘습니다. 메모리는 MiB입니다.
- 서버와 로컬 PC의 UTC 시계가 맞아야 합니다. 파이프라인은 각 회차의 시간 범위를 EC2에 전달해 해당 구간을 내려받습니다. 회차 중 Tick 예산을 초과한 횟수는 같은 서버 파일의 인접 샘플 간 카운터 차이로 계산합니다.
- PNG 생성 자체는 성능 테스트 성공을 의미하지 않습니다. 테스트 성공/실패와 측정 데이터 누락을 별도로 표시합니다.
- `pipeline.ps1`은 테스트 실패·수집 실패·보고서 실패·정리 실패 시 종료 코드 1을 반환합니다. 봇 취소 코드 130을 받으면 남은 회차를 진행하지 않습니다. 시작 전 빌드/설정 오류는 실행 전에 중단됩니다.
- 실행 중 진행 단계별 정확한 종료 시각은 현재 기록하지 않으므로 단계 구간 색칠은 제공하지 않습니다. 이미지는 원본 측정으로 생성한 정적 그래프입니다.

## 검증

```powershell
./tests/Test-Reports.ps1
./tests/Test-Ec2Scripts.ps1
./tests/Test-PipelineCleanup.ps1
```

보고서 테스트는 `SYNTHETIC DATA`로 표시한 가상 데이터로 수치 계산, 실행 시간 필터링, 누락 처리, PNG·HTML 생성을 확인합니다. 로컬 연결 실패 결과도 이미지와 배치 목록에 남습니다. 2026년 11월 28일에는 서울 EC2에서 봇 2개의 smoke 시나리오를 완료하고 수집된 서버 CSV와 보고서를 대조했습니다. [실측 기록](devlog/2026-11-28.md#서울-ec2-smoke-실측)
