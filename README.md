# FullSee.Web

롤(WEB) 소재 연속 검사 프로그램. 여러 대의 Inspector가 촬상하고 검사한 결과를 Ethernet으로 Master에 보내고, Master는 롤의 어느 위치에 불량이 있는지 보여 준다.

- **FullSee.Inspector:** 카메라 한 대를 맡아 촬상, 검사, 전송. 최대 8대
- **FullSee.Master:** Lot 시작과 정지, 결과 취합, 불량 맵
- 영상 처리는 C++(OpenCV), 연결은 C++/CLI, 화면은 C# WPF(.NET 11)

지금은 **가상 카메라**로만 동작한다. 구조와 남은 일은 [docs/architecture.md](docs/architecture.md)에 있다.

## 빌드

1. Visual Studio 2026(18.11 이상)에 **.NET 데스크톱 개발**, **C++를 사용한 데스크톱 개발**, 개별 구성 요소 **C++/CLI 지원 (최신 v14x 빌드 도구용)**을 설치한다.
2. OpenCV 4.12.0을 준비한다. 방법은 [sdk/README.md](sdk/README.md)에 있다.
3. FullSee 공통 라이브러리를 만든다. 비공개 저장소인 FullSee의 소스가 필요하며, 결과는 `packages`에 들어가고 Git에는 올라가지 않는다.

   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\Update-FullSee.ps1
   ```
4. 개발자 PowerShell에서 빌드한다.

   ```powershell
   msbuild FullSee.Web.slnx -restore -m -v:minimal -p:Configuration=Release -p:Platform=x64
   ```

## 실행

```powershell
powershell -ExecutionPolicy Bypass -File tools\Start-Demo.ps1
```

Master 하나와 `config/inspectors.json`에 적힌 Inspector가 모두 켜진다. Master에서 **시작(F5)**을 누른다. 따로 켤 때는 `FullSee.Inspector.exe --id 2`처럼 번호를 준다.

설정은 실행 폴더의 `config`에 있다.

| 파일 | 내용 |
|---|---|
| `master.json` | 기다리는 주소와 포트, Inspector 대수(1~8), 롤의 폭 |
| `inspectors.json` | Master 주소, 카메라 분해능, 검출 기준값, Inspector별 위치 |

처음에는 같은 PC(`127.0.0.1`)에서만 연결된다. PC를 나누려면 `address`와 `masterHost`를 Master PC의 장비망 IP로 바꾼다. 통신에 암호와 인증이 없으므로 외부와 분리된 장비망에서만 쓴다.

## 시험

GitHub에서는 자동으로 시험하지 않는다. 올리기 전에 노트북에서 빌드하고 시험한다. 화면 시험은 창이 잠깐 뜨고, 그린 화면을 실행 폴더의 `TestResults`에 남긴다.

```powershell
dotnet test --project tests/FullSee.Web.Tests --no-build -c Release -p:Platform=x64
```
