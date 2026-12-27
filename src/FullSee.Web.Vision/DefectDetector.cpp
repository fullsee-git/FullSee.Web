#include "DefectDetector.h"
#include <algorithm>
#include <cstdlib>
#include <emmintrin.h>
#include <opencv2/imgproc.hpp>
#include <stdexcept>

namespace fullsee::web {

namespace {

constexpr int CellSize = 64;
constexpr int BackgroundRadius = 64;    // 이보다 넓게 천천히 변하는 밝기는 조명으로 본다
constexpr int MaxSampledLines = 256;    // 255 * 256 이 uint16 에 들어간다

struct Cell { int column, row; };

void CopyImage(const uint8_t* image, int stride, int width, int lines, const cv::Rect& box, Defect& defect)
{
    // 큰 불량은 전체가 들어오도록 줄여서 담는다.
    int step = std::max(1, (std::max(box.width, box.height) + DefectImageSize - 1) / DefectImageSize);
    int left = box.x + box.width / 2 - step * DefectImageSize / 2, top = box.y + box.height / 2 - step * DefectImageSize / 2;
    left = std::clamp(left, 0, std::max(0, width - step * DefectImageSize));
    top = std::clamp(top, 0, std::max(0, lines - step * DefectImageSize));
    for (int y = 0; y < DefectImageSize; ++y) {
        const uint8_t* row = image + static_cast<size_t>(std::min(top + y * step, lines - 1)) * stride;
        for (int x = 0; x < DefectImageSize; ++x) defect.image[y * DefectImageSize + x] = row[std::min(left + x * step, width - 1)];
    }
}

}

struct DefectDetector::Work {
    std::vector<Cell> stack, cluster;
    std::vector<uint8_t> maskMemory;
    std::vector<__m128i> outside;
    cv::Mat labels, stats, centers;
};

DefectDetector::DefectDetector(const DetectSettings& settings, int width, int lines)
    : settings_(settings), width_(width), lines_(lines), columns_((width + CellSize - 1) / CellSize), rows_((lines + CellSize - 1) / CellSize),
      sums_(width), prefix_(width + 1), background_(width), lower_(width), upper_(width), cells_(static_cast<size_t>(columns_) * rows_),
      work_(std::make_unique<Work>())
{
    if (width <= 0 || lines <= 0) throw std::invalid_argument("영상 크기가 잘못되었습니다");
    if (settings.darkThreshold < 1 || settings.brightThreshold < 1 || settings.maxDefectsPerFrame < 1) throw std::invalid_argument("검출 기준값은 1 이상이어야 합니다");
    work_->maskMemory.resize(static_cast<size_t>(width) * lines);
    work_->outside.resize(columns_);
}

DefectDetector::~DefectDetector() = default;

bool DefectDetector::Inspect(const uint8_t* image, int stride, int64_t firstLine, std::vector<FrameDefect>& defects)
{
    MeasureBackground(image, stride);
    int found = FindCells(image, stride);
    if (found == 0) return true;
    // 절반 넘게 다르면 불량이 아니라 소재가 없거나 조명이 꺼진 것이다. 모양을 구하느라 검사가 밀리지 않게 한다.
    if (found > static_cast<int>(cells_.size()) / 2) return false;
    return Measure(image, stride, firstLine, defects);
}

// 세로 평균을 폭 방향으로 넓게 고른 값을 배경으로 쓴다. 넓게 고르므로 길게 이어진 줄 불량이 배경으로 묻히지 않는다.
void DefectDetector::MeasureBackground(const uint8_t* image, int stride)
{
    int step = (lines_ + MaxSampledLines - 1) / MaxSampledLines, count = 0;
    std::fill(sums_.begin(), sums_.end(), uint16_t{0});
    const __m128i zero = _mm_setzero_si128();
    for (int y = 0; y < lines_; y += step, ++count) {
        const uint8_t* row = image + static_cast<size_t>(y) * stride;
        int x = 0;
        for (; x + 16 <= width_; x += 16) {
            __m128i pixels = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row + x));
            __m128i* low = reinterpret_cast<__m128i*>(&sums_[x]);
            __m128i* high = reinterpret_cast<__m128i*>(sums_.data() + x + 8);
            _mm_storeu_si128(low, _mm_add_epi16(_mm_loadu_si128(low), _mm_unpacklo_epi8(pixels, zero)));
            _mm_storeu_si128(high, _mm_add_epi16(_mm_loadu_si128(high), _mm_unpackhi_epi8(pixels, zero)));
        }
        for (; x < width_; ++x) sums_[x] = static_cast<uint16_t>(sums_[x] + row[x]);
    }
    for (int x = 0; x < width_; ++x) prefix_[x + 1] = prefix_[x] + sums_[x];
    for (int x = 0; x < width_; ++x) {
        // 가장자리에서도 좌우 폭을 같게 해 기울어진 조명에서 치우치지 않게 한다.
        int radius = std::min({ BackgroundRadius, x, width_ - 1 - x });
        uint64_t divisor = static_cast<uint64_t>(2 * radius + 1) * count;
        int value = static_cast<int>((prefix_[x + radius + 1] - prefix_[x - radius] + divisor / 2) / divisor);
        background_[x] = static_cast<uint8_t>(value);
        lower_[x] = static_cast<uint8_t>(std::max(0, value - settings_.darkThreshold));
        upper_[x] = static_cast<uint8_t>(std::min(255, value + settings_.brightThreshold));
    }
}

// 메모리를 줄 순서로 읽는다. 칸 순서로 읽으면 CPU 가 다음 값을 미리 읽지 못해 느리다.
int DefectDetector::FindCells(const uint8_t* image, int stride)
{
    const __m128i zero = _mm_setzero_si128();
    __m128i* outside = work_->outside.data();
    int found = 0;
    for (int row = 0; row < rows_; ++row) {
        int top = row * CellSize, bottom = std::min(top + CellSize, lines_);
        std::fill(work_->outside.begin(), work_->outside.end(), zero);
        for (int y = top; y < bottom; ++y) {
            const uint8_t* line = image + static_cast<size_t>(y) * stride;
            int x = 0;
            for (; x + 16 <= width_; x += 16) {
                __m128i pixels = _mm_loadu_si128(reinterpret_cast<const __m128i*>(line + x));
                __m128i low = _mm_loadu_si128(reinterpret_cast<const __m128i*>(&lower_[x]));
                __m128i high = _mm_loadu_si128(reinterpret_cast<const __m128i*>(&upper_[x]));
                __m128i& cell = outside[x / CellSize];
                cell = _mm_or_si128(cell, _mm_or_si128(_mm_subs_epu8(low, pixels), _mm_subs_epu8(pixels, high)));
            }
            for (; x < width_; ++x)
                if (line[x] < lower_[x] || line[x] > upper_[x]) outside[x / CellSize] = _mm_set1_epi8(1);
        }
        for (int column = 0; column < columns_; ++column) {
            bool isFound = _mm_movemask_epi8(_mm_cmpeq_epi8(outside[column], zero)) != 0xFFFF;
            cells_[static_cast<size_t>(row) * columns_ + column] = isFound;
            found += isFound;
        }
    }
    return found;
}
bool DefectDetector::Measure(const uint8_t* image, int stride, int64_t firstLine, std::vector<FrameDefect>& defects)
{
    for (int startRow = 0; startRow < rows_; ++startRow) {
        for (int startColumn = 0; startColumn < columns_; ++startColumn) {
            if (!cells_[static_cast<size_t>(startRow) * columns_ + startColumn]) continue;

            // 붙어 있는 칸을 한 묶음으로 모은다. 불량은 묶음 밖으로 나가지 않는다.
            Cell low{ startColumn, startRow }, high = low;
            work_->cluster.clear();
            work_->stack.assign(1, low);
            cells_[static_cast<size_t>(startRow) * columns_ + startColumn] = 0;
            while (!work_->stack.empty()) {
                Cell cell = work_->stack.back();
                work_->stack.pop_back();
                work_->cluster.push_back(cell);
                low = { std::min(low.column, cell.column), std::min(low.row, cell.row) };
                high = { std::max(high.column, cell.column), std::max(high.row, cell.row) };
                for (int row = std::max(0, cell.row - 1); row <= std::min(rows_ - 1, cell.row + 1); ++row)
                    for (int column = std::max(0, cell.column - 1); column <= std::min(columns_ - 1, cell.column + 1); ++column)
                        if (uint8_t& next = cells_[static_cast<size_t>(row) * columns_ + column]; next) {
                            next = 0;
                            work_->stack.push_back({ column, row });
                        }
            }

            int left = low.column * CellSize, top = low.row * CellSize;
            int right = std::min((high.column + 1) * CellSize, width_), bottom = std::min((high.row + 1) * CellSize, lines_);
            cv::Mat mask(bottom - top, right - left, CV_8UC1, work_->maskMemory.data());
            mask.setTo(0);
            for (const Cell& cell : work_->cluster) {
                int cellLeft = cell.column * CellSize, cellTop = cell.row * CellSize;
                int cellRight = std::min(cellLeft + CellSize, width_), cellBottom = std::min(cellTop + CellSize, lines_);
                for (int y = cellTop; y < cellBottom; ++y) {
                    const uint8_t* line = image + static_cast<size_t>(y) * stride;
                    uint8_t* target = mask.ptr<uint8_t>(y - top) - left;
                    for (int x = cellLeft; x < cellRight; ++x) target[x] = line[x] < lower_[x] || line[x] > upper_[x];
                }
            }

            int count = cv::connectedComponentsWithStats(mask, work_->labels, work_->stats, work_->centers, 8, CV_32S);
            for (int i = 1; i < count; ++i) {
                const int* stats = work_->stats.ptr<int>(i);
                cv::Rect box(stats[cv::CC_STAT_LEFT] + left, stats[cv::CC_STAT_TOP] + top, stats[cv::CC_STAT_WIDTH], stats[cv::CC_STAT_HEIGHT]);
                bool touchesTop = box.y == 0, touchesBottom = box.y + box.height == lines_;
                // 프레임 끝에 걸린 조각은 작아도 이웃 프레임과 합쳐 본 뒤에 판단한다.
                if (stats[cv::CC_STAT_AREA] < settings_.minArea && !touchesTop && !touchesBottom) continue;
                if (static_cast<int>(defects.size()) >= settings_.maxDefectsPerFrame) return false;

                FrameDefect& found = defects.emplace_back();
                found.touchesTop = touchesTop;
                found.touchesBottom = touchesBottom;
                Defect& defect = found.defect;
                defect.firstLine = firstLine + box.y;
                defect.lastLine = firstLine + box.y + box.height - 1;
                defect.left = box.x;
                defect.right = box.x + box.width - 1;
                defect.centerX = work_->centers.at<double>(i, 0) + left;
                defect.centerLine = static_cast<double>(firstLine + top) + work_->centers.at<double>(i, 1);
                defect.area = stats[cv::CC_STAT_AREA];
                int64_t sum = 0;
                for (int y = box.y; y < box.y + box.height; ++y) {
                    const uint8_t* line = image + static_cast<size_t>(y) * stride;
                    const int* label = work_->labels.ptr<int>(y - top) - left;
                    for (int x = box.x; x < box.x + box.width; ++x) {
                        if (label[x] != i) continue;
                        int difference = line[x] - background_[x];
                        sum += difference;
                        defect.contrast = std::max(defect.contrast, std::abs(difference));
                    }
                }
                defect.kind = sum < 0 ? DefectKind::Dark : DefectKind::Bright;
                CopyImage(image, stride, width_, lines_, box, defect);
            }
        }
    }
    return true;
}

}
