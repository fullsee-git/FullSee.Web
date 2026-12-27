#include "VirtualCamera.h"
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <stdexcept>
#include <thread>

namespace fullsee::web {

namespace {

constexpr int BackgroundLines = 509;    // 소수로 두어 프레임마다 다른 무늬가 나오게 한다
constexpr int BlockLines = 2048;        // 이 간격마다 불량을 하나까지 심는다. 불량은 블록을 넘지 않는다
constexpr int EdgeMargin = 100;
constexpr int DefectDepth = 70;

uint64_t Mix(uint64_t value)
{
    value += 0x9E3779B97F4A7C15ull;
    value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9ull;
    value = (value ^ (value >> 27)) * 0x94D049BB133111EBull;
    return value ^ (value >> 31);
}

// 블록 번호로만 정해지는 난수
class BlockRandom {
public:
    BlockRandom(unsigned seed, int64_t block) : state_(Mix(Mix(seed) ^ static_cast<uint64_t>(block))) {}
    double Next() { state_ = Mix(state_); return static_cast<double>(state_ >> 11) / 9007199254740992.0; }
    int Range(int low, int high) { return low + static_cast<int>(Next() * (high - low + 1)); }
private:
    uint64_t state_;
};

double NowMicros()
{
    using namespace std::chrono;
    return static_cast<double>(duration_cast<microseconds>(system_clock::now().time_since_epoch()).count());
}

void Draw(const PlantedDefect& defect, uint8_t* target, int stride, int lines, int64_t firstLine)
{
    int64_t from = std::max(defect.firstLine, firstLine), to = std::min(defect.lastLine, firstLine + lines - 1);
    double centerX = (defect.left + defect.right) / 2.0, radiusX = (defect.right - defect.left) / 2.0;
    double centerY = (defect.lastLine - defect.firstLine) / 2.0, radiusY = centerY;
    int depth = defect.shape == PlantedDefect::Shape::BrightSpot ? DefectDepth : -DefectDepth;
    for (int64_t line = from; line <= to; ++line) {
        uint8_t* row = target + (line - firstLine) * stride;
        double dy = (static_cast<double>(line - defect.firstLine) - centerY) / radiusY;
        for (int x = defect.left; x <= defect.right; ++x) {
            if (defect.shape != PlantedDefect::Shape::Scratch) {
                double dx = (x - centerX) / radiusX;
                if (dx * dx + dy * dy > 1.0) continue;
            }
            row[x] = static_cast<uint8_t>(std::clamp(row[x] + depth, 0, 255));
        }
    }
}

}

VirtualCamera::VirtualCamera(const VirtualCameraSettings& settings) : settings_(settings)
{
    if (settings.width < EdgeMargin * 4) throw std::invalid_argument("가상 카메라의 폭이 너무 작습니다");
    // 조명은 가운데가 밝고, 소재에는 약한 무늬가 있다.
    background_.resize(static_cast<size_t>(settings.width) * BackgroundLines);
    for (int x = 0; x < settings.width; ++x) {
        double fromCenter = (x - settings.width / 2.0) / (settings.width / 2.0);
        double light = 140 - 30 * fromCenter * fromCenter;
        for (int y = 0; y < BackgroundLines; ++y) {
            uint64_t noise = Mix((static_cast<uint64_t>(y) << 32) ^ static_cast<uint64_t>(x) ^ (static_cast<uint64_t>(settings.seed) << 50));
            background_[static_cast<size_t>(y) * settings.width + x] = static_cast<uint8_t>(light + static_cast<int>(noise % 13) - 6);
        }
    }
}

double VirtualCamera::PositionNow() const
{
    return (NowMicros() - static_cast<double>(settings_.startUnixMicros)) * settings_.linesPerSecond / 1e6;
}

bool VirtualCamera::Grab(uint8_t* target, int stride, int lines, int64_t& firstLine, const std::atomic<bool>& stop)
{
    bool paced = settings_.linesPerSecond > 0;
    // 소재가 이미 흐르고 있으면 지금 위치부터 찍는다.
    if (next_ < 0) next_ = paced ? std::max<int64_t>(0, static_cast<int64_t>(PositionNow())) / lines * lines : 0;
    // 영상을 만드는 속도가 소재를 따라가지 못하면 지나간 곳은 찍지 못한 것이다.
    if (paced && PositionNow() - static_cast<double>(next_) > 3.0 * lines) next_ = static_cast<int64_t>(PositionNow()) / lines * lines;
    if (settings_.lineLimit > 0 && next_ + lines > settings_.lineLimit) return false;

    firstLine = next_;
    if (target != nullptr) {
        for (int y = 0; y < lines; ++y)
            std::memcpy(target + static_cast<size_t>(y) * stride,
                background_.data() + static_cast<size_t>((firstLine + y) % BackgroundLines) * settings_.width, settings_.width);
        for (const PlantedDefect& defect : Planted(settings_, firstLine, firstLine + lines)) Draw(defect, target, stride, lines, firstLine);
    }
    // 마지막 줄이 카메라 아래를 지나갈 때까지 기다린다.
    while (paced) {
        if (stop) return false;
        double seconds = (static_cast<double>(next_ + lines) - PositionNow()) / settings_.linesPerSecond;
        if (seconds <= 0) break;
        std::this_thread::sleep_for(std::chrono::duration<double>(std::min(seconds, 0.05)));
    }
    next_ += lines;
    return !stop;
}

std::vector<PlantedDefect> VirtualCamera::Planted(const VirtualCameraSettings& settings, int64_t firstLine, int64_t endLine)
{
    std::vector<PlantedDefect> planted;
    for (int64_t block = firstLine / BlockLines; block * BlockLines < endLine; ++block) {
        BlockRandom random(settings.seed, block);
        if (random.Next() >= settings.defectRate) continue;
        PlantedDefect defect;
        defect.shape = static_cast<PlantedDefect::Shape>(random.Range(0, 2));
        defect.firstLine = block * BlockLines + random.Range(10, 500);
        defect.left = random.Range(EdgeMargin, settings.width - EdgeMargin * 2);
        if (defect.shape == PlantedDefect::Shape::Scratch) {
            defect.right = defect.left + random.Range(2, 5);
            defect.lastLine = defect.firstLine + random.Range(100, 1500);
        } else {
            // 짝수로 두어 가장자리의 픽셀이 반드시 칠해지게 한다.
            defect.right = defect.left + random.Range(4, 25) * 2;
            defect.lastLine = defect.firstLine + random.Range(4, 25) * 2;
        }
        if (defect.lastLine >= firstLine && defect.firstLine < endLine) planted.push_back(defect);
    }
    return planted;
}

}
