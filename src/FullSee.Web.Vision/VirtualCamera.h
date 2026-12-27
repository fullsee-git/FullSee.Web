#pragma once
#include "LineSource.h"
#include "WebTypes.h"

namespace fullsee::web {

struct VirtualCameraSettings {
    int width = 8192;
    double linesPerSecond = 20000;  // 0 이면 검사가 받는 대로 가장 빠르게 낸다
    int64_t startUnixMicros = 0;    // 엔코더가 0 인 시각. 모든 Inspector 가 같은 값을 받아 위치를 맞춘다
    int64_t lineLimit = 0;          // 0 보다 크면 그 줄까지만 낸다 (시험용)
    unsigned seed = 1;              // 카메라마다 달라야 불량 위치가 다르다
    double defectRate = 0.3;        // 2048줄마다 불량이 하나 있을 확률
};

// 가상 카메라가 심은 불량. 시험에서 검출 결과와 비교한다.
struct PlantedDefect {
    enum class Shape { DarkSpot, BrightSpot, Scratch } shape = Shape::DarkSpot;
    int64_t firstLine = 0;
    int64_t lastLine = 0;
    int left = 0;
    int right = 0;
};

// 흐르는 롤 소재를 흉내 낸다. 같은 seed 와 줄 번호에서는 언제나 같은 영상이 나온다.
class VirtualCamera final : public LineSource {
public:
    explicit VirtualCamera(const VirtualCameraSettings& settings);
    bool Grab(uint8_t* target, int stride, int lines, int64_t& firstLine, const std::atomic<bool>& stop) override;
    bool CanWait() const override { return settings_.linesPerSecond <= 0; }

    // [firstLine, endLine) 에 걸친 불량
    static std::vector<PlantedDefect> Planted(const VirtualCameraSettings& settings, int64_t firstLine, int64_t endLine);

private:
    double PositionNow() const;

    VirtualCameraSettings settings_;
    std::vector<uint8_t> background_;
    int64_t next_ = -1;
};

}
