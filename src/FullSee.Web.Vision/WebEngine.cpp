#define NOMINMAX
#include "WebEngine.h"
#include "EngineCore.h"
#include <algorithm>
#include <chrono>
#include <cstring>
#include <malloc.h>
#include <new>
#include <opencv2/core.hpp>
#include <stdexcept>
#include <windows.h>

namespace fullsee::web {

namespace {

constexpr size_t MaxWaitingBatches = 2000;
// 이보다 길게 이어지는 불량은 끊어서 알린다. 끝없이 이어지는 줄 불량도 제때 보이게 한다.
constexpr int MaxOpenFrames = 10;

void Merge(Defect& target, const Defect& other)
{
    double total = static_cast<double>(target.area + other.area);
    target.centerX = (target.centerX * target.area + other.centerX * other.area) / total;
    target.centerLine = (target.centerLine * target.area + other.centerLine * other.area) / total;
    // 대표 이미지와 종류는 더 큰 쪽을 따른다.
    if (other.area > target.area) {
        target.image = other.image;
        target.kind = other.kind;
    }
    target.area += other.area;
    target.contrast = std::max(target.contrast, other.contrast);
    target.firstLine = std::min(target.firstLine, other.firstLine);
    target.lastLine = std::max(target.lastLine, other.lastLine);
    target.left = std::min(target.left, other.left);
    target.right = std::max(target.right, other.right);
}

}

EngineCore::EngineCore(const EngineSettings& settings, std::unique_ptr<LineSource> source)
    : settings_(settings), stride_((settings.width + 63) / 64 * 64), source_(std::move(source))
{
    if (settings.width < 1 || settings.linesPerFrame < 1) throw std::invalid_argument("영상 크기가 잘못되었습니다");
    if (settings.workerCount < 1) throw std::invalid_argument("검사 스레드는 1개 이상이어야 합니다");
    if (settings.bufferCount < settings.workerCount + 2) throw std::invalid_argument("영상 버퍼는 검사 스레드 수보다 2개 이상 많아야 합니다");
    if (settings.previewWidth < 1 || settings.previewHeight < 1) throw std::invalid_argument("화면용 영상 크기가 잘못되었습니다");
    if (source_ == nullptr) throw std::invalid_argument("카메라가 없습니다");

    preview_.resize(static_cast<size_t>(settings.previewWidth) * settings.previewHeight);
    size_t size = static_cast<size_t>(stride_) * settings.linesPerFrame * settings.bufferCount;
    memory_ = static_cast<uint8_t*>(_aligned_malloc(size, 64));
    if (memory_ == nullptr) throw std::bad_alloc();
    // 검사 중에 처음 쓰느라 느려지지 않게 미리 모두 건드린다.
    std::memset(memory_, 0, size);
    for (int i = 0; i < settings.bufferCount; ++i) freeBuffers_.push_back(i);
}

EngineCore::~EngineCore()
{
    {
        std::lock_guard guard(lock_);
        stop_ = isAborted_ = true;
    }
    frameAdded_.notify_all();
    bufferFreed_.notify_all();
    resultAdded_.notify_all();
    batchTaken_.notify_all();
    for (std::thread& thread : threads_) thread.join();
    _aligned_free(memory_);
}

void EngineCore::Start()
{
    if (!threads_.empty()) throw std::logic_error("이미 시작했습니다");
    // 프레임마다 스레드 하나가 맡으므로 OpenCV 가 안에서 또 나누지 않게 한다.
    cv::setNumThreads(1);
    threads_.reserve(settings_.workerCount + 2);
    threads_.emplace_back([this] { Collect(); });
    for (int i = 0; i < settings_.workerCount; ++i) threads_.emplace_back([this] { Inspect(); });
    threads_.emplace_back([this] {
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
        Grab();
    });
}

void EngineCore::Grab()
{
    int64_t expected = 0;
    try {
        while (!stop_) {
            Frame frame;
            {
                std::unique_lock guard(lock_);
                if (source_->CanWait()) bufferFreed_.wait(guard, [this] { return isAborted_ || !freeBuffers_.empty(); });
                if (!freeBuffers_.empty()) {
                    frame.buffer = freeBuffers_.back();
                    freeBuffers_.pop_back();
                }
            }
            uint8_t* target = frame.buffer < 0 ? nullptr : BufferOf(frame.buffer);
            if (!source_->Grab(target, stride_, settings_.linesPerFrame, frame.firstLine, stop_)) break;

            if (frame.firstLine > expected) AddMissed(expected, frame.firstLine - expected, MissedReason::NotGrabbed);
            expected = frame.firstLine + settings_.linesPerFrame;
            if (target == nullptr) {
                AddMissed(frame.firstLine, settings_.linesPerFrame, MissedReason::NotGrabbed);
            } else {
                std::lock_guard guard(lock_);
                frame.sequence = sequence_++;
                frames_.push_back(frame);
                ++status_.frames;
                status_.waitingFrames = static_cast<int>(frames_.size());
                status_.maxWaitingFrames = std::max(status_.maxWaitingFrames, status_.waitingFrames);
            }
            frameAdded_.notify_one();
            std::lock_guard guard(lock_);
            status_.position = expected;
        }
    }
    catch (const std::exception& e) { Fail(e.what()); }
    {
        std::lock_guard guard(lock_);
        isGrabEnded_ = true;
    }
    frameAdded_.notify_all();
    resultAdded_.notify_all();
}

void EngineCore::AddMissed(int64_t firstLine, int64_t lineCount, MissedReason reason)
{
    FrameResult result;
    result.firstLine = firstLine;
    result.missed.push_back({ firstLine, lineCount, reason });
    int64_t sequence;
    {
        std::lock_guard guard(lock_);
        sequence = sequence_++;
    }
    AddResult(sequence, std::move(result));
}

void EngineCore::Inspect()
{
    std::unique_ptr<DefectDetector> detector;
    while (true) {
        Frame frame;
        {
            std::unique_lock guard(lock_);
            frameAdded_.wait(guard, [this] { return isAborted_ || (batches_.size() < MaxWaitingBatches && (isGrabEnded_ || !frames_.empty())); });
            if (isAborted_ || frames_.empty()) return;
            frame = frames_.front();
            frames_.pop_front();
            status_.waitingFrames = static_cast<int>(frames_.size());
        }

        auto started = std::chrono::steady_clock::now();
        FrameResult result;
        result.firstLine = frame.firstLine;
        try {
            if (!detector) detector = std::make_unique<DefectDetector>(settings_.detect, settings_.width, settings_.linesPerFrame);
            result.isInspected = true;
            if (!detector->Inspect(BufferOf(frame.buffer), stride_, frame.firstLine, result.defects))
                result.missed.push_back({ frame.firstLine, settings_.linesPerFrame, MissedReason::TooManyDefects });
            if (wantsPreview_.exchange(false)) MakePreview(frame);
        }
        catch (const std::exception& e) {
            Fail(e.what());
            result.isInspected = false;
            result.defects.clear();
            result.missed.assign(1, { frame.firstLine, settings_.linesPerFrame, MissedReason::InspectionError });
        }
        std::chrono::duration<double> elapsed = std::chrono::steady_clock::now() - started;
        {
            std::lock_guard guard(lock_);
            freeBuffers_.push_back(frame.buffer);
            inspectSeconds_ += elapsed.count();
            status_.inspectMs = inspectSeconds_ * 1000 / static_cast<double>(++inspected_);
        }
        bufferFreed_.notify_one();
        AddResult(frame.sequence, std::move(result));
    }
}

void EngineCore::AddResult(int64_t sequence, FrameResult result)
{
    {
        std::lock_guard guard(lock_);
        for (const MissedRange& range : result.missed) status_.missedLines += range.lineCount;
        results_.emplace(sequence, std::move(result));
    }
    resultAdded_.notify_one();
}

void EngineCore::Collect()
{
    int64_t next = 0, openLine = -1;    // openLine: 아직 끝나지 않은 불량이 이어질 줄
    std::vector<Defect> open;
    const int64_t maxOpenLines = static_cast<int64_t>(MaxOpenFrames) * settings_.linesPerFrame;

    while (true) {
        FrameResult result;
        ResultBatch batch;
        bool isLast = false;
        {
            std::unique_lock guard(lock_);
            // 검사 스레드가 아직 넣지 않은 결과가 있을 수 있으므로, 끝났는지는 번호로 본다.
            resultAdded_.wait(guard, [&] { return isAborted_ || results_.count(next) != 0 || (isGrabEnded_ && next == sequence_); });
            if (isAborted_) break;
            if (auto found = results_.find(next); found != results_.end()) {
                result = std::move(found->second);
                results_.erase(found);
                ++next;
            } else {
                isLast = true;
            }
        }
        auto emit = [&](const Defect& defect) { if (defect.area >= settings_.detect.minArea) batch.defects.push_back(defect); };

        // 앞 프레임의 아래 끝에 닿은 불량을 이 프레임의 위 끝에 닿은 불량과 합친다.
        bool continues = !isLast && result.isInspected && result.firstLine == openLine;
        std::vector<Defect> nextOpen;
        std::vector<Defect> closing = std::move(open);
        open.clear();
        for (FrameDefect& found : result.defects) {
            Defect defect = found.defect;
            if (continues && found.touchesTop) {
                // 앞쪽 불량 하나가 여러 갈래로 갈라지면 첫 갈래에만 합치고 나머지는 따로 센다.
                for (size_t i = 0; i < closing.size();) {
                    const Defect& before = closing[i];
                    if (before.left <= defect.right + 1 && defect.left <= before.right + 1) {
                        Merge(defect, before);
                        closing.erase(closing.begin() + static_cast<std::ptrdiff_t>(i));
                    } else {
                        ++i;
                    }
                }
            }
            if (found.touchesBottom && defect.lastLine - defect.firstLine < maxOpenLines) nextOpen.push_back(defect);
            else emit(defect);
        }
        for (const Defect& defect : closing) emit(defect);
        open = std::move(nextOpen);
        openLine = result.firstLine + settings_.linesPerFrame;

        std::sort(batch.defects.begin(), batch.defects.end(), [](const Defect& a, const Defect& b) { return a.firstLine < b.firstLine; });
        batch.missed = std::move(result.missed);
        batch.endLine = result.firstLine + settings_.linesPerFrame;
        if (!result.isInspected && !batch.missed.empty()) batch.endLine = batch.missed.back().firstLine + batch.missed.back().lineCount;

        std::unique_lock guard(lock_);
        // 받는 쪽이 멈추면 여기서 기다린다. 검사 스레드도 함께 멈추므로 메모리가 끝없이 늘지 않고, 그동안은 찍지 못한 구간이 된다.
        batchTaken_.wait(guard, [this] { return isAborted_ || batches_.size() < MaxWaitingBatches; });
        if (isAborted_) break;
        if (isLast) {
            batch.endLine = status_.position;
            isCollectEnded_ = true;
        }
        batches_.push_back(std::move(batch));
        batchAdded_.notify_all();
        if (isLast) return;
    }
}

bool EngineCore::Take(ResultBatch& batch, int timeoutMs)
{
    {
        std::unique_lock guard(lock_);
        batchAdded_.wait_for(guard, std::chrono::milliseconds(timeoutMs), [this] { return isCollectEnded_ || !batches_.empty(); });
        if (batches_.empty()) return false;
        batch = std::move(batches_.front());
        batches_.pop_front();
    }
    batchTaken_.notify_one();
    frameAdded_.notify_all();
    return true;
}

bool EngineCore::IsEnded() const
{
    std::lock_guard guard(lock_);
    return isCollectEnded_ && batches_.empty();
}

EngineStatus EngineCore::Status() const
{
    std::lock_guard guard(lock_);
    return status_;
}

void EngineCore::Fail(const char* message)
{
    std::lock_guard guard(lock_);
    status_.error = message;
}

void EngineCore::MakePreview(const Frame& frame)
{
    std::lock_guard guard(previewLock_);
    const uint8_t* image = BufferOf(frame.buffer);
    for (int y = 0; y < settings_.previewHeight; ++y) {
        const uint8_t* row = image + static_cast<size_t>(static_cast<int64_t>(y) * settings_.linesPerFrame / settings_.previewHeight) * stride_;
        uint8_t* target = preview_.data() + static_cast<size_t>(y) * settings_.previewWidth;
        for (int x = 0; x < settings_.previewWidth; ++x) target[x] = row[static_cast<int64_t>(x) * settings_.width / settings_.previewWidth];
    }
    previewLine_ = frame.firstLine;
    hasPreview_ = true;
}

bool EngineCore::TakePreview(uint8_t* target, int size, int64_t& firstLine)
{
    std::lock_guard guard(previewLock_);
    if (!hasPreview_) return false;
    if (size != static_cast<int>(preview_.size())) throw std::invalid_argument("화면용 영상 크기가 맞지 않습니다");
    std::memcpy(target, preview_.data(), preview_.size());
    firstLine = previewLine_;
    hasPreview_ = false;
    wantsPreview_ = true;
    return true;
}

WebEngine::WebEngine(const EngineSettings& settings, std::unique_ptr<LineSource> source) : core_(std::make_unique<EngineCore>(settings, std::move(source))) {}
WebEngine::~WebEngine() = default;
void WebEngine::Start() { core_->Start(); }
void WebEngine::RequestStop() { core_->RequestStop(); }
bool WebEngine::Take(ResultBatch& batch, int timeoutMs) { return core_->Take(batch, timeoutMs); }
bool WebEngine::IsEnded() const { return core_->IsEnded(); }
EngineStatus WebEngine::Status() const { return core_->Status(); }
bool WebEngine::TakePreview(uint8_t* target, int size, int64_t& firstLine) { return core_->TakePreview(target, size, firstLine); }

}