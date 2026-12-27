#pragma once
#include "WebTypes.h"
#include <memory>

namespace fullsee::web {

// 프레임 하나에서 찾은 불량. 위아래 끝에 닿으면 이웃 프레임의 불량과 이어질 수 있다.
struct FrameDefect {
    Defect defect;
    bool touchesTop = false;
    bool touchesBottom = false;
};

// 두 단계로 검사한다.
// 1. 전체 영역을 64x64 칸으로 나눠 배경과 다른 픽셀이 있는 칸만 고른다 (SIMD).
// 2. 고른 칸에서만 불량의 모양을 구한다 (OpenCV).
// 작업 메모리를 재사용하므로 스레드마다 하나씩 만든다.
class DefectDetector {
public:
    DefectDetector(const DetectSettings& settings, int width, int lines);
    ~DefectDetector();

    // 불량이 너무 많아 다 구하지 못하면 false.
    bool Inspect(const uint8_t* image, int stride, int64_t firstLine, std::vector<FrameDefect>& defects);

private:
    struct Work;
    void MeasureBackground(const uint8_t* image, int stride);
    int FindCells(const uint8_t* image, int stride);
    bool Measure(const uint8_t* image, int stride, int64_t firstLine, std::vector<FrameDefect>& defects);

    DetectSettings settings_;
    int width_, lines_, columns_, rows_;
    std::vector<uint16_t> sums_;
    std::vector<uint64_t> prefix_;
    std::vector<uint8_t> background_, lower_, upper_, cells_;
    std::unique_ptr<Work> work_;
};

}
