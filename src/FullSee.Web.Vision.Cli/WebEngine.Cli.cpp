#include "WebEngine.Cli.h"
#include "VirtualCamera.h"
#include "WebEngine.h"
#include <cstring>
#include <exception>

namespace FullSee::Web::Vision::Cli {

namespace native = fullsee::web;

namespace {

// C++ 의 메시지는 UTF-8 이다.
System::String^ ToManaged(const char* text)
{
    int length = static_cast<int>(std::strlen(text));
    return length == 0 ? System::String::Empty : System::Text::Encoding::UTF8->GetString(reinterpret_cast<unsigned char*>(const_cast<char*>(text)), length);
}

System::Exception^ ToManaged(const std::exception& e) { return gcnew System::InvalidOperationException(ToManaged(e.what())); }

native::VirtualCameraSettings ToNative(int width, NativeVirtualCamera^ source)
{
    native::VirtualCameraSettings camera;
    camera.width = width;
    camera.linesPerSecond = source->LinesPerSecond;
    camera.startUnixMicros = source->StartUnixMicros;
    camera.lineLimit = source->LineLimit;
    camera.seed = source->Seed;
    camera.defectRate = source->DefectRate;
    return camera;
}

NativeDefect^ ToManaged(const native::Defect& source)
{
    NativeDefect^ defect = gcnew NativeDefect();
    defect->Kind = static_cast<int>(source.kind);
    defect->FirstLine = source.firstLine;
    defect->LastLine = source.lastLine;
    defect->Left = source.left;
    defect->Right = source.right;
    defect->CenterX = source.centerX;
    defect->CenterLine = source.centerLine;
    defect->Area = source.area;
    defect->Contrast = source.contrast;
    defect->Image = gcnew array<System::Byte>(static_cast<int>(source.image.size()));
    System::Runtime::InteropServices::Marshal::Copy(System::IntPtr(const_cast<uint8_t*>(source.image.data())), defect->Image, 0, defect->Image->Length);
    return defect;
}

}

NativeWebEngine^ NativeWebEngine::WithVirtualCamera(NativeEngineSettings^ settings, NativeVirtualCamera^ camera)
{
    native::EngineSettings engine;
    engine.width = settings->Width;
    engine.linesPerFrame = settings->LinesPerFrame;
    engine.bufferCount = settings->BufferCount;
    engine.workerCount = settings->WorkerCount;
    engine.previewWidth = settings->PreviewWidth;
    engine.previewHeight = settings->PreviewHeight;
    engine.detect.darkThreshold = settings->DarkThreshold;
    engine.detect.brightThreshold = settings->BrightThreshold;
    engine.detect.minArea = settings->MinArea;
    engine.detect.maxDefectsPerFrame = settings->MaxDefectsPerFrame;
    try { return gcnew NativeWebEngine(new native::WebEngine(engine, std::make_unique<native::VirtualCamera>(ToNative(settings->Width, camera)))); }
    catch (const std::exception& e) { throw ToManaged(e); }
}

NativeWebEngine::!NativeWebEngine()
{
    delete engine_;
    engine_ = nullptr;
}

native::WebEngine* NativeWebEngine::Engine()
{
    if (engine_ == nullptr) throw gcnew System::ObjectDisposedException("NativeWebEngine");
    return engine_;
}

void NativeWebEngine::Start()
{
    try { Engine()->Start(); }
    catch (const std::exception& e) { throw ToManaged(e); }
}

void NativeWebEngine::RequestStop() { Engine()->RequestStop(); }

NativeBatch^ NativeWebEngine::Take(int timeoutMs)
{
    native::ResultBatch source;
    if (!Engine()->Take(source, timeoutMs)) return nullptr;
    NativeBatch^ batch = gcnew NativeBatch();
    batch->EndLine = source.endLine;
    batch->Defects = gcnew array<NativeDefect^>(static_cast<int>(source.defects.size()));
    for (int i = 0; i < batch->Defects->Length; ++i) batch->Defects[i] = ToManaged(source.defects[i]);
    batch->Missed = gcnew array<NativeMissedRange>(static_cast<int>(source.missed.size()));
    for (int i = 0; i < batch->Missed->Length; ++i) {
        NativeMissedRange range;
        range.FirstLine = source.missed[i].firstLine;
        range.LineCount = source.missed[i].lineCount;
        range.Reason = static_cast<int>(source.missed[i].reason);
        batch->Missed[i] = range;
    }
    return batch;
}

bool NativeWebEngine::IsEnded::get() { return Engine()->IsEnded(); }

NativeStatus^ NativeWebEngine::GetStatus()
{
    native::EngineStatus source = Engine()->Status();
    NativeStatus^ status = gcnew NativeStatus();
    status->Position = source.position;
    status->Frames = source.frames;
    status->MissedLines = source.missedLines;
    status->WaitingFrames = source.waitingFrames;
    status->MaxWaitingFrames = source.maxWaitingFrames;
    status->InspectMs = source.inspectMs;
    status->Error = ToManaged(source.error.c_str());
    return status;
}

bool NativeWebEngine::TakePreview(array<System::Byte>^ target, System::Int64% firstLine)
{
    pin_ptr<System::Byte> pixels = &target[0];
    int64_t line = 0;
    try { if (!Engine()->TakePreview(pixels, target->Length, line)) return false; }
    catch (const std::exception& e) { throw ToManaged(e); }
    firstLine = line;
    return true;
}

array<NativePlantedDefect>^ NativeWebEngine::Planted(int width, NativeVirtualCamera^ camera, System::Int64 firstLine, System::Int64 endLine)
{
    std::vector<native::PlantedDefect> source = native::VirtualCamera::Planted(ToNative(width, camera), firstLine, endLine);
    array<NativePlantedDefect>^ planted = gcnew array<NativePlantedDefect>(static_cast<int>(source.size()));
    for (int i = 0; i < planted->Length; ++i) {
        planted[i].Shape = static_cast<int>(source[i].shape);
        planted[i].FirstLine = source[i].firstLine;
        planted[i].LastLine = source[i].lastLine;
        planted[i].Left = source[i].left;
        planted[i].Right = source[i].right;
    }
    return planted;
}

}
