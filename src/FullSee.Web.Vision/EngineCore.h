#pragma once
#include "DefectDetector.h"
#include "LineSource.h"
#include <condition_variable>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <thread>

namespace fullsee::web {

// WebEngine 의 내부. C++/CLI 는 <mutex> 와 <thread> 를 읽지 못하므로 이 헤더는 .cpp 에서만 쓴다.
// 촬상과 검사를 동시에 돌린다.
//   촬상 스레드 -> 검사 스레드 여러 개(프레임마다 하나씩) -> 정리 스레드(위치 순서로 맞추고 프레임에 걸친 불량을 합침) -> Take
// 빈 버퍼가 없으면 사용 중인 영상을 덮어쓰지 않고, 찍지 못한 구간을 MissedRange 로 알린다.
class EngineCore {
public:
    EngineCore(const EngineSettings& settings, std::unique_ptr<LineSource> source);
    // 꺼내지 않은 결과는 버린다. 모두 받으려면 RequestStop 뒤에 IsEnded 가 될 때까지 Take 를 부른다.
    ~EngineCore();
    EngineCore(const EngineCore&) = delete;
    EngineCore& operator=(const EngineCore&) = delete;

    void Start();
    // 바로 반환한다. 이미 찍은 프레임의 검사는 끝까지 한다.
    void RequestStop() { stop_ = true; }

    // 결과가 없으면 timeoutMs 까지 기다린다. 없으면 false.
    bool Take(ResultBatch& batch, int timeoutMs);
    // 멈췄고 결과도 모두 꺼냈다.
    bool IsEnded() const;
    EngineStatus Status() const;

    // 마지막 화면용 영상을 복사하고 첫 줄 번호를 돌려준다. 앞에 받은 뒤로 새 영상이 없으면 false. 요청이 있을 때만 다음 영상을 만든다.
    bool TakePreview(uint8_t* target, int size, int64_t& firstLine);

private:
    struct Frame { int64_t sequence = 0, firstLine = 0; int buffer = -1; };
    struct FrameResult {
        int64_t firstLine = 0;
        bool isInspected = false;
        std::vector<FrameDefect> defects;
        std::vector<MissedRange> missed;
    };

    void Grab();
    void Inspect();
    void Collect();
    void AddResult(int64_t sequence, FrameResult result);
    void AddMissed(int64_t firstLine, int64_t lineCount, MissedReason reason);
    void Fail(const char* message);
    void MakePreview(const Frame& frame);
    uint8_t* BufferOf(int index) const { return memory_ + static_cast<size_t>(index) * stride_ * settings_.linesPerFrame; }

    const EngineSettings settings_;
    const int stride_;
    std::unique_ptr<LineSource> source_;
    uint8_t* memory_ = nullptr;
    std::atomic<bool> stop_{ false };

    mutable std::mutex lock_;
    std::condition_variable frameAdded_, bufferFreed_, resultAdded_, batchAdded_, batchTaken_;
    std::vector<int> freeBuffers_;
    std::deque<Frame> frames_;
    std::map<int64_t, FrameResult> results_;    // 순서를 기다리는 결과
    std::deque<ResultBatch> batches_;
    int64_t sequence_ = 0;                      // 촬상 스레드가 매긴 다음 번호
    bool isGrabEnded_ = false, isCollectEnded_ = false, isAborted_ = false;
    EngineStatus status_;
    double inspectSeconds_ = 0;
    int64_t inspected_ = 0;

    std::mutex previewLock_;
    std::atomic<bool> wantsPreview_{ true };
    std::vector<uint8_t> preview_;
    int64_t previewLine_ = 0;
    bool hasPreview_ = false;

    std::vector<std::thread> threads_;
};

}
