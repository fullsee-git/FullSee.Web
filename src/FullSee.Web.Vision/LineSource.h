#pragma once
#include <atomic>
#include <cstdint>

namespace fullsee::web {

// 라인스캔 카메라와 엔코더. 카메라 제품마다 하나씩 구현한다.
class LineSource {
public:
    virtual ~LineSource() = default;

    // lines 줄을 target 에 채우고 첫 줄의 엔코더 번호를 firstLine 에 넣는다. 번호가 건너뛰면 그 사이는 촬상하지 못한 것이다.
    // target 이 nullptr 이면 빈 버퍼가 없는 것이므로 한 프레임 분량을 흘려보낸다.
    // stop 이 켜져 더 촬상하지 않으면 false.
    virtual bool Grab(uint8_t* target, int stride, int lines, int64_t& firstLine, const std::atomic<bool>& stop) = 0;

    // 받는 쪽에 자리가 날 때까지 기다릴 수 있으면 true. 실제 카메라는 정해진 속도로 찍으므로 false 이다.
    virtual bool CanWait() const { return false; }
};

}
