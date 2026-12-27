# 외부 SDK 보관 규칙

이 저장소는 **공개**이다. 제조사 SDK는 재배포를 금지하는 경우가 많으므로 이 폴더의 내용은 Git에 올리지 않는다(`.gitignore`).

## OpenCV

[OpenCV 4.12.0 Windows 배포판](https://github.com/opencv/opencv/releases/tag/4.12.0)의 `build` 폴더를 쓴다. 다음 순서로 찾는다.

1. `OpenCvDir` 환경 변수 (`include`와 `x64`가 들어 있는 폴더)
2. `sdk/opencv/4.12.0/build`
3. 이 저장소 옆에 있는 `FullSee/sdk/opencv/4.12.0/build`
