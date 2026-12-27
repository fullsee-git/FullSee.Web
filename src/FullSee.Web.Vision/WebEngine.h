#pragma once
#include "LineSource.h"
#include "WebTypes.h"
#include <memory>

namespace fullsee::web {

class EngineCore;

// 촬상과 검사를 자기 스레드에서 동시에 돌리는 엔진. 동작은 EngineCore.h 에 적었다.
class WebEngine {
public:
    WebEngine(const EngineSettings& settings, std::unique_ptr<LineSource> source);
    // 꺼내지 않은 결과는 버린다. 모두 받으려면 RequestStop 뒤에 IsEnded 가 될 때까지 Take 를 부른다.
    ~WebEngine();
    WebEngine(const WebEngine&) = delete;
    WebEngine& operator=(const WebEngine&) = delete;

    void Start();
    void RequestStop();
    bool Take(ResultBatch& batch, int timeoutMs);
    bool IsEnded() const;
    EngineStatus Status() const;
    bool TakePreview(uint8_t* target, int size, int64_t& firstLine);

private:
    std::unique_ptr<EngineCore> core_;
};

}