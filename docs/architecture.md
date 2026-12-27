# FullSee.Web 구조

## 프로젝트

| 프로젝트 | 역할 | 참조 |
|---|---|---|
| `src/FullSee.Web.Vision` | 촬상과 검사 엔진 (순수 C++, OpenCV) | OpenCV |
| `src/FullSee.Web.Vision.Cli` | 엔진을 C#에 노출하는 얇은 연결 (C++/CLI) | Vision |
| `src/FullSee.Web.Core` | 결과 형식, 설정, Lot 하나의 검사 흐름, 불량 맵 자료 | 없음 |
| `src/FullSee.Web.Network` | Master와 Inspector 사이의 TCP 통신 | Core |
| `src/FullSee.Web.Controls` | 두 프로그램이 함께 쓰는 WPF 모양과 불량 맵 컨트롤 | Core, FullSee 패키지 |
| `src/FullSee.Inspector` | Inspector 프로그램 | Controls, Network, Cli |
| `src/FullSee.Master` | Master 프로그램 | Controls, Network |

### FullSee 공통 라이브러리

`FullSee.Abstractions`와 `FullSee.Controls`를 패키지로 받아 색, 기본 컨트롤, 메시지창, 화면 언어(`L.T`)를 함께 쓴다. 버전 끝의 `g48c79ba`는 FullSee의 커밋이고, `tools/Update-FullSee.ps1`을 실행할 때만 바뀐다.

나중에 분리할 수 있도록 다음을 지킨다.

- **WEB 전용 기능은 FullSee에 넣지 않는다.** 필요하면 이 저장소에 만든다.
- FullSee 패키지는 화면 프로젝트(`Web.Controls`, `Master`, `Inspector`)에서만 쓴다. `Vision`, `Core`, `Network`는 FullSee를 모른다.
- 분리할 때는 그 커밋의 두 프로젝트를 `src`에 복사하고 `PackageReference`를 `ProjectReference`로 바꾼다. 이름이 같으므로 다른 코드는 그대로 둔다.

이 저장소는 공개이고 FullSee는 비공개이므로 `packages/FullSee.*.nupkg`는 올리지 않는다.

## 검사 흐름

```
[C++] LineSource ─▶ 촬상 스레드 ─▶ 검사 스레드 N개 ─▶ 정리 스레드 ─▶ [C#] InspectionRun ─▶ Outbox ─▶ TCP ─▶ Master
                       ▲    영상 버퍼를 돌려 씀    │
                       └───────────────────────────┘
```

- **촬상과 검사는 동시에 돈다.** 롤은 기다려 주지 않으므로 검사가 끝나야 다음 장을 찍는 방식은 쓰지 않는다.
- 영상 버퍼는 시작할 때 모두 확보하고 돌려 쓴다. 카메라가 버퍼에 바로 쓰고 검사도 그 자리에서 하므로 영상을 복사하지 않는다.
- **빈 버퍼가 없으면 사용 중인 영상을 덮어쓰지 않는다.** 그 구간을 건너뛰고 `MissedRange`로 알린다.
- 프레임 하나를 스레드 하나가 맡는다. 폭 방향으로 나누지 않아 나눈 경계에서 불량이 쪼개지지 않는다.
- 정리 스레드가 결과를 위치 순서로 맞추고, 프레임 위아래에 걸친 불량을 하나로 합친다. 10프레임보다 길게 이어지는 불량은 끊어서 알린다.
- 촬상과 검사는 C++ 스레드에서만 돌아 C#의 가비지 수집과 화면에 멈추지 않는다. C#에는 불량 정보(64x64 이미지 포함)와 화면용 축소 영상만 넘긴다.

### 검출

1. **배경:** 세로 평균을 폭 방향 129픽셀로 고른 값. 천천히 변하는 조명은 배경이 되고, 길게 이어진 줄 불량은 배경에 묻히지 않는다.
2. **전체 영역(SIMD):** 배경보다 기준값 넘게 어둡거나 밝은 픽셀이 있는 64x64 칸만 고른다.
3. **고른 칸(OpenCV):** 붙어 있는 픽셀을 묶어 위치, 크기, 면적, 밝기 차이를 구한다.

칸의 절반 넘게 배경과 다르거나 한 프레임의 불량이 `maxDefectsPerFrame`을 넘으면 `TooManyDefects` 구간으로 알린다. 양품으로 넘기지 않는다.

### 위치

- **길이:** 모든 Inspector가 함께 쓰는 엔코더의 줄 번호 x `lineMm`. 지금은 가상 엔코더가 Lot의 시작 시각으로 줄 번호를 만든다. 한 PC에서는 정확하지만 PC를 나누면 시계 차이만큼 어긋나므로 실제 장비에는 엔코더 신호가 필요하다.
- **폭:** `offsetMm` + 픽셀 x `pixelMm`.
- 픽셀을 mm로 바꾸는 곳은 `NativeEngine`뿐이다.
- 카메라가 겹쳐 보는 폭은 아직 처리하지 않는다. 겹치게 놓으면 같은 불량이 두 번 나온다.

## 통신

Inspector가 Master에 연결한다. 형식은 `Protocol`에 있고, 바꾸면 `Protocol.Version`을 올린다.

| 방향 | 메시지 |
|---|---|
| Inspector → Master | `Hello`, `ResultsMessage`(번호 있음), `StatusMessage`(0.2초마다) |
| Master → Inspector | `Welcome`, `Rejected`, `LotChanged`, `Ack` |

- 결과에는 1부터 번호를 매기고, Master가 `Ack`를 보낼 때까지 `Outbox`에 보관한다. 다시 연결하면 Master가 받은 다음 번호부터 보내므로 빠지거나 겹치지 않는다.
- **Master와 끊겨도 검사는 계속한다.** 결과가 20,000건 넘게 밀리면 이미지를 빼고, 1,000,000건을 넘으면 버리고 그 수를 화면에 알린다.
- 5초 동안 오가는 것이 없으면 끊긴 것으로 본다.
- 받은 값은 길이와 범위를 확인하고, 어긋나면 그 연결만 끊는다.

## 화면 (MVVM)

- **View:** XAML과 바인딩. 코드 비하인드에는 창 닫기와 타이머만 둔다.
- **ViewModel:** `CommunityToolkit.Mvvm`. 창과 `Dispatcher`를 모른다.
- **Model:** `MasterStation`, `InspectorStation`과 `Core`. 화면을 모른다.
- 화면은 결과가 올 때가 아니라 0.1초마다 `Refresh`로 바뀐다. 불량이 몰려도 통신과 검사를 막지 않는다.
- 불량 맵은 도형 대신 비트맵 하나에 칠한다.
- 색은 `Dark.xaml`의 이름만 쓴다. 초록, 빨강, 주황은 판정과 상태에만 쓴다.
- 보이는 글은 `L.T`와 `{controls:T}`로 감싼다. 영어 번역 파일은 아직 없다.

## 아직 없는 것

- 실제 카메라, 엔코더, 조명, I/O, PLC 연결. 카메라는 `LineSource`를 구현해 더한다.
- 결과 DB 저장. 불량 맵은 Master의 메모리에만 최근 20 Lot까지 있고, 프로그램을 끄면 사라진다.
- 검사 중에 Master를 다시 켜면 Lot을 이어 가지 못하고 Inspector가 정지한다.
- 원본 영상 저장, 불량 분류, 레시피, 마킹과 설비 정지 신호.
