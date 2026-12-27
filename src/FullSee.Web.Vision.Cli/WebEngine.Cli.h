#pragma once
// C++ 엔진을 C# 에 보이는 얇은 연결. 픽셀은 불량 이미지와 화면용 축소 영상만 넘긴다.

namespace fullsee::web { class WebEngine; }

namespace FullSee::Web::Vision::Cli {

public ref class NativeEngineSettings sealed
{
public:
    property int Width;
    property int LinesPerFrame;
    property int BufferCount;
    property int WorkerCount;
    property int PreviewWidth;
    property int PreviewHeight;
    property int DarkThreshold;
    property int BrightThreshold;
    property int MinArea;
    property int MaxDefectsPerFrame;
};

public ref class NativeVirtualCamera sealed
{
public:
    property double LinesPerSecond;
    property System::Int64 StartUnixMicros;
    property System::Int64 LineLimit;
    property System::UInt32 Seed;
    property double DefectRate;
};

public ref class NativeDefect sealed
{
public:
    property int Kind;
    property System::Int64 FirstLine;
    property System::Int64 LastLine;
    property int Left;
    property int Right;
    property double CenterX;
    property double CenterLine;
    property System::Int64 Area;
    property int Contrast;
    property array<System::Byte>^ Image;
};

public value struct NativeMissedRange
{
    System::Int64 FirstLine;
    System::Int64 LineCount;
    int Reason;
};

public value struct NativePlantedDefect
{
    int Shape;
    System::Int64 FirstLine;
    System::Int64 LastLine;
    int Left;
    int Right;
};

public ref class NativeBatch sealed
{
public:
    property System::Int64 EndLine;
    property array<NativeDefect^>^ Defects;
    property array<NativeMissedRange>^ Missed;
};

public ref class NativeStatus sealed
{
public:
    property System::Int64 Position;
    property System::Int64 Frames;
    property System::Int64 MissedLines;
    property int WaitingFrames;
    property int MaxWaitingFrames;
    property double InspectMs;
    property System::String^ Error;
};

/// 한 스레드에서만 해제한다. 해제할 때 다른 스레드가 쓰고 있으면 안 된다.
public ref class NativeWebEngine sealed
{
public:
    static NativeWebEngine^ WithVirtualCamera(NativeEngineSettings^ settings, NativeVirtualCamera^ camera);
    ~NativeWebEngine() { this->!NativeWebEngine(); }
    !NativeWebEngine();

    void Start();
    void RequestStop();
    /// 결과가 없으면 nullptr.
    NativeBatch^ Take(int timeoutMs);
    property bool IsEnded { bool get(); }
    NativeStatus^ GetStatus();
    bool TakePreview(array<System::Byte>^ target, System::Int64% firstLine);

    /// 가상 카메라가 심은 불량. 시험에서 쓴다.
    static array<NativePlantedDefect>^ Planted(int width, NativeVirtualCamera^ camera, System::Int64 firstLine, System::Int64 endLine);

private:
    NativeWebEngine(fullsee::web::WebEngine* engine) : engine_(engine) {}
    fullsee::web::WebEngine* Engine();
    fullsee::web::WebEngine* engine_;
};

}
