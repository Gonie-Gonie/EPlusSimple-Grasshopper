# EPlusSimple 원본 수정 추적표

EPlusSimple 유지보수자가 재현하고 수정할 수 있도록 원본에서 확인한 오류와 우회 동작을 기록한다. 확인 기준은 EPlusSimple/IDragon 0.8.2, EnergyPlus 26.2.0 Windows 빌드 `4bd7a1f26f`다. 각 행의 함수명은 원본 소스와 이 저장소의 호환성 기록에서 그대로 검색할 수 있다. [검증한 원본 커밋](https://github.com/snu-bslab/EPlusSimple/tree/36bdd95bc4cba26ef95848f5c99d910f4646d33b) · [선언별 검증 기록](../../upstream/main/symbol-evidence.json) · [예외별 영향과 근거](../../upstream/main/compatibility-exceptions.yml)

## 원본 수정 후보

| 원본 함수 | 재현 입력과 관찰 결과 | 원본에서 확인할 수정점과 회귀 기준 |
|---|---|---|
| `Radiator.to_idf_object` (온수·증기), `ElectricRadiator.to_idf_object` (전기) | ASHRAE 140 모델에서 용량 2,450.5 W, 복사 비율 0.21로 지정하면 수신 표면 목록이 비게 된다. EnergyPlus는 각각 `GetHWBaseboardInput`, `GetSteamBaseboardInput`, `GetElectricBaseboardInput`에서 최소 표면 그룹 수 부족으로 종료한다. | 승인된 C# 동작은 인체 배분을 0으로 두고 존의 수신 표면에 면적 비례로 배분한다. 원본 3개는 종료 코드 1, 수신 필드만 고친 대조군 3개와 C#이 직접 출력한 모델 3개는 종료 코드 0과 심각 오류 0건이었다. 일반 GRM 변환의 기본 복사 비율은 0이다. [원본 HVAC](https://github.com/snu-bslab/EPlusSimple/blob/36bdd95bc4cba26ef95848f5c99d910f4646d33b/src/idragon/dragon/hvac.py) · [재현 스크립트](../../scripts/verify-radiant-design-days.ps1) |
| `SequentialLoadFractionController.run` | 전기 난방기 하나에 명시적인 OFF 스케줄을 주고 냉방 전용 팬코일과 묶으면 말단 객체 생성은 성공한다. 이후 모델에 그룹을 추가할 때 `AttributeError: 'Schedule' object has no attribute 'changetype'`가 발생한다. | 실제 `Schedule.astype` 계약에 맞게 변환하고, OFF 상태가 유지되는지 확인한다. 같은 그룹의 기본 가용성 조건과 모드별 순차 분율을 비교한다. [그룹 입력 및 원본 관찰](../../fixtures/reference/python-0.8.2/hvac-terminal-emission.json) · [C# 회귀 시험](../../tests/SimpleDragon/Dragons.SimpleDragon.Core.Tests/MainHvacTerminalEmissionTests.cs) |
| `RuleSet.element_min`, `RuleSet.element_max` | 상수 1.0인 REAL 규칙 집합에 정수 2를 넘기면, 두 함수 모두 스칼라에서 `other.name`을 읽어 `AttributeError: 'int' object has no attribute 'name'`를 일으킨다. | 선언된 숫자 인수를 분기한 후 이름을 만든다. 이 입력의 원소별 최솟값은 1, 최댓값은 2다. 규칙 집합끼리의 연산도 함께 비교한다. [원본 프로파일](https://github.com/snu-bslab/EPlusSimple/blob/36bdd95bc4cba26ef95848f5c99d910f4646d33b/src/idragon/dragon/profile.py) · [검증 입력 생성기](../../tools/python-reference/generate_profile_core_arithmetic.py) |
| `RuleSet.astype`, `Schedule.astype` | REAL 상수 스케줄에 `astype(ScheduleType.FRACTION, inplace=True)`를 적용하면 자식 평일 스케줄은 FRACTION이 되지만 상위 규칙 집합과 스케줄은 REAL로 남는다. | 제자리 변환 후 상위와 하위의 유형을 확인한다. 복사 변환에서는 원본을 보존하고, 반환된 계층 전체에 같은 유형을 적용한다. [프로파일 회귀 시험](../../tests/InvisibleDragon/Dragons.InvisibleDragon.Core.Tests/Profile/CurrentProfileCasesTests.cs) |
| `Schedule.unify_compactized_schedules` | 두 스케줄의 기간을 합칠 때 한쪽에 비어 있는 기간이 있으면 그 구간의 규칙 집합 자리에 `None`이 들어간다. | 해당 기간을 명시적으로 거부하거나 빈 기간의 의미를 정의한다. C#은 빈 구간을 오류로 보고한다. 예외 기록에서 `validated-schedule-unify-coverage`를 검색하면 단측 공백과 중간 공백의 검증 범위를 찾을 수 있다. [예외 기록](../../upstream/main/compatibility-exceptions.yml) |
| `GreenRetrofitModel.averaged_exteriorfloor_Uvalue`, `GreenRetrofitModel._dragonize_surface` | 중부2의 단일 외기 바닥(56.25 m²)에 현행 단열기준과 전기 복사 바닥난방을 적용하면 원본 요약은 0.20 W/(m²·K), 실제 변환된 바닥 구성에 표면 열저항을 적용한 값은 0.17 W/(m²·K)다. | 요약 계산은 단열기준 조회 시 바닥난방 여부를 전달하지 않는다. 모델 변환과 같은 선택 기준으로 일치시킨다. 빈티지 단열기준 및 온수 바닥난방에서도 재현됐다. 아래 해결 이력의 0.8.1 예외와 별도인 값 차이다. [전기 바닥난방 입력](../../fixtures/compatibility/0.8.1/absorption-default-explicit-electric-radiant.grm) · [온수 바닥난방 입력](../../fixtures/compatibility/0.8.1/district-shared-fcu-radiator-radiant-dhw.grm) |
| `GreenRetrofitModel.averaged_exteriorwall_Uvalue`, `GreenRetrofitModel._dragonize_surface` | 원본 Kitchen-Sink 예제를 그대로 읽으면 외벽의 면적 가중 요약은 0.5252801412180054, 같은 벽의 변환된 전체 구성으로 계산한 값은 0.3963487392805972 W/(m²·K)다. | 기존 단열체에 보강층을 추가한 벽에서 요약은 보강층만 평가하고 변환은 기존 단열체까지 합친다. `SURF-0x000001`을 개별 비교하면 각각 0.5148573109738158, 0.2846226646570157이다. [원본과 동일한 GRM](<../../fixtures/simple-dragon/0.8.2/grm/Kitchen-Sink example.grm>) |
| `IDD.referenced_map_obj` | 정상 파싱한 버전 지정 IDD에서 공개 속성에 접근해도 초기화되지 않은 `_IDD__referenced_map_obj` 때문에 `AttributeError`가 발생한다. | 초기화 시 참조 맵을 만들거나 파싱된 필드에서 계산한다. 아래 픽스처의 `Consumer:Example.Control` 참조를 조회해 확인한다. [원본 관찰](../../fixtures/reference/python-0.8.2/imugi-schema-oracle.json) |
| `EnergyPlusResult.parse_table` | 원본이 지원 확장자로 열거하는 `tbl.html`, `tbl.xml`을 넘겨도 파서의 지역 변수가 초기화되지 않아 `UnboundLocalError`가 발생한다. | 지원할 형식에는 파서를 제공하고, 지원하지 않는 형식에는 명시적인 오류를 반환한다. 두 입력은 픽스처의 `parser.formats`에 있다. [런처 관찰](../../fixtures/reference/python-0.8.2/idragon-launcher-oracle.json) |
| `EnergyPlusResult.parse_err`, `EnergyPlusError.__init__` | Fatal 행만 있는 오류 로그를 파싱하면 행과 열이 없는 DataFrame이 반환된다. 결과 테이블도 없는 경우, 예외 생성자가 `type` 열을 조회하면서 실제 EnergyPlus 원인 대신 pandas `UndefinedVariableError`를 보고한다. Severe와 Fatal이 함께 있으면 Fatal 행이 누락된다. | Fatal 행을 파싱하고 빈 결과에도 일관된 열을 제공한다. C#은 Severe와 Fatal 제목을 모두 보존한다. 아래의 최소 사례와 두 오류가 함께 있는 픽스처를 확인한다. [런처 관찰](../../fixtures/reference/python-0.8.2/idragon-launcher-oracle.json) · [오류 전달 시험](../../tests/SimpleDragon/Dragons.SimpleDragon.Core.Tests/ModelExecutionRouteTests.cs) |
| `idragon.launcher.run` | 단일 IDF 실행은 호출자가 지정한 `output_dir`을 전달한다. 여러 IDF를 실행하는 경로에서는 개별 `run_single` 호출에 이 인수가 전달되지 않는다. 배치 길이에 맞춰 복제하는 과정에서 호출자가 전달한 원소 하나짜리 목록도 길어질 수 있다. | 배치 실행 시 출력 디렉터리의 계약을 정하고 각 작업에 전달되는 인수와 호출 후 목록을 확인한다. [원본 런처](https://github.com/snu-bslab/EPlusSimple/blob/36bdd95bc4cba26ef95848f5c99d910f4646d33b/src/idragon/launcher.py) · [런처 시험](../../tests/Shared/Dragons.EnergyPlus.Runtime.Tests/MainIdragonLauncherTests.cs) |

Fatal 진단이 사라지는 최소 사례는 원본 0.8.2 Python 환경에서 다음과 같이 재현한다.

```python
from epsimple.core.model import EnergyPlusError
from idragon.launcher import EnergyPlusResult

text = "   **  Fatal  ** Equipment initialization failed.\nElapsed Time=00hr 00min  1.00sec"
_, diagnostics = EnergyPlusResult.parse_err(text)
EnergyPlusError(diagnostics)
```

표 형식 진단은 실제 EnergyPlus 26.2 출력에서도 재현했다. 기본 예제 `1ZoneUncontrolled.idf`로 만든 `eplustbl.xml`을 읽으면 `UnboundLocalError`가 발생한다. HTML 출력의 실제 파일명 `eplustbl.htm`을 넘기면 결과 표가 비어 있고, 같은 파일의 내용을 `parse_table(text, "html")`로 직접 넘기면 `UnboundLocalError`가 발생한다.

원본의 바닥난방 요약 차이는 저장소 루트에서 다음 코드로 확인한다.

```python
from epsimple.constants import ConvectionHeatTransfer
from epsimple.core.construction import CurrentConstruction
from epsimple.core.model import GreenRetrofitModel

model = GreenRetrofitModel.from_grjson("fixtures/compatibility/0.8.1/absorption-default-explicit-electric-radiant.grm")
floor = model.exteriorfloors[0]
floor.construction = CurrentConstruction()
construction = next(s.construction for s in model.to_dragon().zone[0].surface if s.name == floor.ID)
film_resistance = 1 / ConvectionHeatTransfer.IN + 1 / ConvectionHeatTransfer.OUT
print(model.averaged_exteriorfloor_Uvalue, 1 / (film_resistance + 1 / construction.U))
```

같은 원본 환경에서 Kitchen-Sink 외벽 요약도 비교할 수 있다.

```python
from epsimple.constants import ConvectionHeatTransfer as H
from epsimple.core.model import GreenRetrofitModel

model = GreenRetrofitModel.from_grjson("fixtures/simple-dragon/0.8.2/grm/Kitchen-Sink example.grm")
constructions = {s.name: s.construction for z in model.to_dragon().zone for s in z.surface}
walls = model.exteriorwalls
film = 1 / H.IN + 1 / H.OUT
weighted = sum(s.area / (film + 1 / constructions[s.ID].U) for s in walls) / sum(s.area for s in walls)
print(model.averaged_exteriorwall_Uvalue, weighted)
```

두 열관류율 비교의 수치는 원본 Python의 요약과 변환 모델에서 측정했다. C#의 요약과 변환도 각각 별도의 구성 선택 경로를 사용한다. 다음 원본 수정에서는 양쪽 경로를 함께 확인한다. [C# 요약](../../src/SimpleDragon/Dragons.SimpleDragon.Core/Model/GreenRetrofitModel.cs) · [C# 변환](../../src/SimpleDragon/Dragons.SimpleDragon.Core/Conversion/GreenRetrofitConversion.cs)

## 해결 이력과 용량 경계

- **현행 단열기준 외기 바닥 평균 열관류율.** 0.8.1의 `GreenRetrofitModel.averaged_exteriorfloor_Uvalue`는 15 m² 서측 바닥에 `CurrentConstruction`, 30 m² 동측 바닥에 명시적 구성을 쓴 모델에서 `get_U`가 없다는 `AttributeError`를 냈다. 0.8.2와 C#의 면적 가중 결과는 모두 0.5081260051083152 W/(m²·K)다. [0.8.1 관찰](../../fixtures/reference/python-0.8.1/exterior-floor-average-oracle.json) · [0.8.2 관찰](../../fixtures/reference/python-0.8.2/exterior-floor-average-oracle.json)
- **장비 개수와 순차 장비 조회.** 기본 선언의 `EquipmentListAppender.count_current_equipments`는 연속 장비 998개에서 998을, 999개에서 `None`을 반환한다. 원래의 순차 제어기 역시 존재하는 1,000번째 항목을 거부한다. 0.8.2의 정상 모델 내보내기는 시작 시 용량 보정 함수를 설치한다. 목록 용량을 1,000으로 지정했을 때 실제 IDF에서 수정된 장비 카운트와 1,000번째 조회가 모두 성공했다. [원본 시작 시 보정](https://github.com/snu-bslab/EPlusSimple/blob/36bdd95bc4cba26ef95848f5c99d910f4646d33b/src/idragon/idd_capacity_hotfix.py) · [장비 경계 관찰](../../fixtures/reference/python-0.8.2/hvac-appender-runtime.json)
- **확장 필드의 기본 할당량.** 존당 장비 81개, 분기 이름 1,201개는 원본에서 명시적으로 용량을 키우면 처리된다. C#은 확장 가능한 IDF 필드를 자동으로 늘린다. 이 동작은 유지하기로 승인한 설계 차이다. [양쪽 경계 관찰](../../fixtures/reference/python-0.8.2/idf-capacity-oracle.json)
- **에너지원별 1차에너지 환산.** 0.8.2의 `GreenRetrofitResult.to_source_uses`는 7개 에너지원을 이름으로 조회해 각 계수를 적용한다. 과거 Enum 별칭의 순회 순서 문제는 현재 버전의 재현 사례에서 해결됐다. [현재 GRR 결과](../../fixtures/reference/python-0.8.2/current-grr.json.gz)
- **ASHRAE 140 예제 재료 진단.** `legacy-ashrae140-internal-source-material-severe`는 원본과 C# 모두에서 발생하는 예제 입력의 예외다. 해당 회귀 사례에서만 `InitConductionTransferFunctions: Found Material that is too thin and/or too highly conductive`라는 지정된 재료 진단 1건을 허용한다. 예제 재료를 수정하면 양쪽 실행에서 같은 진단이 사라지는지 확인한다. [사례와 허용 진단](../../fixtures/compatibility/cases.json)

## 다음 원본 업데이트에서 확인하는 방법

저장소 루트에서 `dev.cmd setup -InstallEnergyPlus -RequireEnergyPlus`로 환경을 준비하고, `dev.cmd reference -Mode Verify`로 고정한 Python 입력과 관찰값을 재생한다. 라디에이터 사례는 다음 명령으로 원본·대조군·C#의 IDF와 진단 로그를 함께 보존한다.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-radiant-design-days.ps1
```

원본에서 동작이 바뀌면 해당 입력을 다시 실행하고 수정 커밋·버전과 새 관찰값을 이 문서에 기록한다. 같은 변경에서 해당 선언의 검증 기록과 호환성 예외를 갱신한다. 이전 버전의 실패 픽스처는 해결 이력을 확인할 수 있도록 보존한다.
