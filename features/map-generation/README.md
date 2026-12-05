# 맵 리소스 생성

서버 저장소의 `maps/input/`에 Blender 맵을 넣고 저장소 루트에서 실행한다.

```powershell
python features/map-generation/build_maps.py
```

예를 들어 `maps/input/Arena.blend`는 `maps/generated/Arena.json`이 된다. 실행할 때마다 입력 폴더 바로 아래의 모든 .blend 파일을 다시 변환한다. 파일별로 성공한 결과만 교체한다. 입력을 지워도 이전 출력은 남는다. 두 폴더의 맵 파일은 Git에서 제외한다. Blender를 자동으로 찾지 못하면 `--blender "경로/blender.exe"`를 지정한다.

리소스는 활성 씬의 정적 메시 이름, 월드 좌표 정점, 삼각형을 담는다. 서버는 충돌에, Unity는 지형 표시에 사용한다.

충돌 메시는 `Collision`이라는 이름의 컬렉션(하위 컬렉션 포함)에 넣는다. 이 컬렉션이 있으면 그 안의 메시만 내보내고, 밖에 있는 메시는 화면 장식으로 보고 건너뛴다. 건너뛴 개수는 변환 로그에 출력된다. 경고선도 충돌 메시에만 생성한다. `Collision` 컬렉션이 없는 이전 원본(PhysicsLab, TeamDeathmatch)은 지금처럼 모든 메시를 내보내며, 출력은 바이트 단위로 같다. 컬렉션은 있는데 메시가 없으면 변환이 실패한다. 텍스처와 조명은 이 형식의 범위 밖이다. 변환 코드는 [공통 메시 익스포터](../../tools/physics_lab/export_map.py)에서 관리한다.

`Spawn`·`JumpPad`로 시작하는 Empty는 선택 항목인 `spawns`·`jumpPads` 배열로 기록된다. 서버는 `spawns`의 위치를 입장과 리스폰에 사용하며, `jumpPads`는 아직 사용하지 않는다. 필드 설명은 [Atrium 설계 문서](../../docs/AtriumMapDesign.md#맵-json-확장)에 있다.

### 개인전 맵 검사

[Atrium](../../docs/AtriumMapDesign.md)처럼 스폰이 있는 맵은 현재 이동 규칙(점프 정점 1.8m, 계단 오르기 없음, 걷기 5m/s)으로 도달성·스폰 시야·노출도·패드 궤적·이동 시간을 검사할 수 있다. numpy와 matplotlib이 필요하다.

```powershell
python features/map-generation/verify_arena.py maps/generated/Atrium.json
python features/map-generation/plot_map.py maps/generated/Atrium.json atrium-plan.png
```

### 게임 리소스로 등록하기

등록된 맵은 `maps/<이름>/<이름>.json` 한 파일을 서버와 Unity가 함께 쓴다. 서버는 빌드할 때 이 파일을 내장하고, [Unity 설치 스크립트](../../integrations/Unity/Install.ps1)는 같은 파일을 클라이언트의 `Resources/Maps/`로 복사한다. 서버는 입장 응답(JoinAck)에 맵 번호와 파일 체크섬을 보낸다. Unity는 그 번호의 맵을 표시하고, 체크섬이 다르면 상태 표시줄에 재설치를 안내한다. 지금 등록된 맵은 PhysicsLab(1)과 Atrium(2)이다.

| 단계 | 명령 또는 위치 |
| --- | --- |
| 원본 편집 | 에셋 저장소 `Map/Atrium.blend`, 충돌 메시는 `Collision` 컬렉션 |
| 내보내기·검사·교체 | `python features/map-generation/publish_map.py Atrium`. Blender 변환과 `verify_arena.py`를 모두 통과해야 `maps/Atrium/Atrium.json`을 바꾼다. |
| 서버 반영 | 지형 JSON을 바꾸면 서버를 다시 빌드한다. [server.yaml](../../server.yaml)의 `rooms.mapSelection.pool`에서 방마다 부팅 시 맵을 랜덤 선택한다. 환경변수 `SERVER_ROOM_MAPS`로 고정 배치를 지정할 수 있다. [실행 설정](../../docs/Protocol.md#run) |
| Unity 반영 | `Install.ps1`을 다시 실행한다. 프로토콜 DLL, `SyncTestClient.cs`, 맵 JSON과 `.meta`가 함께 갱신된다. |

새 맵을 등록하려면 `GameMaps.cs`에 번호를 추가하고, 서버 `.csproj`의 내장 리소스, `Install.ps1`과 `integrations/Unity/Resources/Maps/`의 `.meta`, `publish_map.py`의 목록에 같은 이름을 넣는다.

### 등록 전 시험해 보기

`maps/generated/`의 결과물을 등록하지 않고 시험하려면 `DEATHWISH_MAP_PATH`에 파일 경로를 지정한다. 서버와 Unity 모두 이 경로로 **PhysicsLab 방의 지형만** 바꾼다. Unity도 같은 환경변수를 설정한 셸에서 실행해야 하며, 양쪽 파일이 다르면 체크섬 경고가 표시된다.

```powershell
$env:DEATHWISH_MAP_PATH = (Resolve-Path maps/generated/Arena.json).Path
dotnet run --project src/DeathWish.Server -- 127.0.0.1 17779
```

### 기본 PhysicsLab 재생성

에셋 저장소에서 편집한 Blender 씬을 서버 충돌과 Unity 지형 표시에 사용할 JSON으로 변환한다. 아래 명령은 서버 저장소 루트 기준이다. 기본 원본 위치는 형제 저장소의 `deathwish-asset/Map/PhysicsLab.blend`다.

```powershell
.\features\map-generation\Export-PhysicsLab.ps1
```

기본 도구는 Windows의 표준 경로에 설치한 Blender 4.2와 PATH의 Python이다. 설치 위치나 출력 파일을 바꾸려면 `-BlenderPath`, `-PythonPath`, `-Source`, `-Output`을 지정한다. 다른 씬을 입력해도 검증 기준은 PhysicsLab의 지형 배치다.

| 단계 | 변경 위치 | 결과 |
| --- | --- | --- |
| 지형 편집 | 에셋 저장소의 `Map/PhysicsLab.blend` | 바닥·벽·경사로·발판 메시 |
| 경고선 생성 | [build_caution_lines.py](build_caution_lines.py) | 내보낼 씬의 가장자리에 경고선을 생성한다. Blender 원본은 그대로 유지한다. |
| 변환 | [export_map.py](../../tools/physics_lab/export_map.py) | 월드 변환과 축 변환을 적용한 정점·삼각형 |
| 검증 | [verify_map.py](../../tools/physics_lab/verify_map.py) | 경사로 높이, 발판 구멍, 링 통로, 경고선 검사 |
| 서버 반영 | [검증된 JSON](../../maps/PhysicsLab/PhysicsLab.json) · [서버 프로젝트](../../src/DeathWish.Server/DeathWish.Server.csproj) · [맵 로더](../../src/DeathWish.Server/Physics/MapResources.cs) | 서버를 다시 빌드하면 마지막 방에 충돌 지형 적용 |
| Unity 반영 | [Unity 설치 스크립트](../../integrations/Unity/Install.ps1) · [연동 방법](../../integrations/Unity/README.md) | Unity 프로젝트에 맵 데이터를 반영한 뒤 같은 방에서 표시 확인 |

변환 없이 현재 JSON만 검사하려면 `python tools/physics_lab/verify_map.py maps/PhysicsLab/PhysicsLab.json`을 실행한다. 실제 캐릭터가 경사로를 왕복하는지는 [이동 회귀 검사](../../tests/DeathWish.ConnectionTests/PhysicsLabTraversalTests.cs)에서 다룬다. [좌표계와 JSON 형식](../../maps/PhysicsLab/README.md)
