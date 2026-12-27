#pragma once
// 이 라이브러리는 순수 C++ 이다. OpenCV 형식은 .cpp 안에서만 쓰고 헤더에는 노출하지 않는다.
// 위치는 모두 엔코더 줄 번호(길이 방향)와 픽셀(폭 방향)이다. mm 로 바꾸는 일은 C# 이 한다.
#include <array>
#include <cstdint>
#include <string>
#include <vector>

namespace fullsee::web {

// 불량 이미지의 한 변(픽셀). C# 의 Defect.ImageSize 와 같아야 한다.
constexpr int DefectImageSize = 64;

struct DetectSettings {
    int darkThreshold = 30;     // 배경보다 이만큼 어두우면 불량
    int brightThreshold = 30;   // 배경보다 이만큼 밝으면 불량
    int minArea = 9;            // 이보다 작은 불량은 버린다 (픽셀 수)
    int maxDefectsPerFrame = 200;
};

struct EngineSettings {
    int width = 8192;           // 카메라의 픽셀 수
    int linesPerFrame = 1024;   // 한 번에 검사하는 줄 수
    int bufferCount = 16;       // 시작할 때 모두 확보해 돌려 쓰는 영상 버퍼 수
    int workerCount = 2;        // 검사 스레드 수
    int previewWidth = 512;
    int previewHeight = 64;     // 한 프레임을 줄인 화면용 영상의 높이
    DetectSettings detect;
};

// 값은 C# 의 DefectKind 와 같아야 한다.
enum class DefectKind : int { Dark = 0, Bright = 1 };

struct Defect {
    DefectKind kind = DefectKind::Dark;
    // 양 끝을 포함한다.
    int64_t firstLine = 0;
    int64_t lastLine = 0;
    int left = 0;
    int right = 0;
    double centerX = 0;
    double centerLine = 0;
    int64_t area = 0;
    int contrast = 0;           // 배경과의 최대 밝기 차이
    std::array<uint8_t, DefectImageSize * DefectImageSize> image{};
};

// 값은 C# 의 MissedReason 과 같아야 한다.
enum class MissedReason : int { NotGrabbed = 0, TooManyDefects = 1, InspectionError = 2 };

// 검사하지 못한 구간. 양품으로 보이지 않도록 반드시 알린다.
struct MissedRange {
    int64_t firstLine = 0;
    int64_t lineCount = 0;
    MissedReason reason = MissedReason::NotGrabbed;
};

// 위치 순서대로 나온다. endLine 앞쪽은 검사가 끝났다.
struct ResultBatch {
    int64_t endLine = 0;
    std::vector<Defect> defects;
    std::vector<MissedRange> missed;
};

struct EngineStatus {
    int64_t position = 0;       // 마지막으로 촬상한 줄 번호
    int64_t frames = 0;
    int64_t missedLines = 0;
    int waitingFrames = 0;      // 검사를 기다리는 프레임
    int maxWaitingFrames = 0;
    double inspectMs = 0;       // 한 프레임 평균 검사 시간
    std::string error;          // 마지막 오류. 없으면 비어 있다.
};

}
