# 부하 테스트

서버 저장소 루트에서 실행한다. 봇은 지정한 시나리오대로 게임 서버에 접속한다. 로컬 테스트는 서버도 같은 PC에서 시작하고, AWS 테스트는 서버를 EC2에 배포하고 봇을 내 PC에서 실행한다.

```powershell
.\start-local-test.ps1 -Scenario .\scenarios\smoke.json
```

| 수정하려는 동작 | 코드 위치와 역할 |
| --- | --- |
| 실행 환경 | [로컬 실행](../../start-local-test.ps1) · [EC2 실행](../../start-aws-test.ps1) · [배포 설정](../../infra/ec2/README.md) |
| 봇 수와 행동 설정 | [시나리오 JSON](../../scenarios) → [설정 해석](../../mockclient/DeathWish.LoadTest/Scenario.cs) |
| 봇의 행동 | [입력 일정](../../mockclient/DeathWish.LoadTest/InputSchedule.cs) · [봇 접속과 실행](../../mockclient/DeathWish.LoadTest/BotRunner.cs) |
| 회차별 실행과 수집 | [배치 진행](../../pipeline.ps1) → [회차 실행](../../test.ps1) |
| 서버 측정값 | [서버 CSV 기록](../../src/DeathWish.Server/PerformanceRecorder.cs) |
| 통계와 그래프 | [보고서 생성](../../report.ps1) → `test-results/batch-*/run-*/report/` |

봇 측 원본은 회차의 `client/`에서 확인한다. 서버 CSV는 회차의 `server/` 또는 로컬 실행이 기록한 경로에서 확인한다. 실행 성공 여부와 오류는 배치의 `runs.json`, 집계 수치와 데이터 출처는 회차의 `report/metrics.json`에 있다.

[실행·실패 복구](../../docs/TestQuickStart.md) · [지표 정의와 보고서 재생성](../../docs/LoadTestReports.md) · [부하 테스트 코드 검증](../../tests/DeathWish.LoadTests)
