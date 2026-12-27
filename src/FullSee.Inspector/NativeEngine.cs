using FullSee.Web.Vision.Cli;

namespace FullSee.Inspector;

/// <summary>C++ 엔진을 IWebEngine 으로 감싼다. 픽셀과 줄 번호를 롤의 mm 로 바꾸는 곳은 여기뿐이다.</summary>
public sealed class NativeEngine : IWebEngine
{
    private const int PreviewWidth = 1024;
    private readonly NativeWebEngine _engine;
    private readonly CameraSettings _camera;
    private readonly double _offsetMm;
    private readonly int _previewHeight;

    public NativeEngine(CameraSettings camera, DetectionSettings detection, NativeVirtualCamera source, double offsetMm)
    {
        (_camera, _offsetMm) = (camera, offsetMm);
        // 화면에서도 실제 비율로 보이게 한다.
        _previewHeight = Math.Max(1, (int)(PreviewWidth * (camera.LinesPerFrame * camera.LineMm) / (camera.WidthPixels * camera.PixelMm)));
        _engine = NativeWebEngine.WithVirtualCamera(new()
        {
            Width = camera.WidthPixels,
            LinesPerFrame = camera.LinesPerFrame,
            BufferCount = camera.BufferCount,
            WorkerCount = camera.WorkerCount,
            PreviewWidth = PreviewWidth,
            PreviewHeight = _previewHeight,
            DarkThreshold = detection.DarkThreshold,
            BrightThreshold = detection.BrightThreshold,
            MinArea = detection.MinAreaPixels,
            MaxDefectsPerFrame = detection.MaxDefectsPerFrame,
        }, source);
    }

    public static NativeEngine ForVirtualWeb(InspectorsSettings settings, InspectorSettings inspector, LotInfo lot) => new(settings.Camera, settings.Detection, new()
    {
        LinesPerSecond = settings.VirtualWeb.SpeedMPerMin * 1000 / 60 / settings.Camera.LineMm,
        StartUnixMicros = (lot.StartsAt - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond,
        // Lot 마다, 카메라마다 불량 위치가 다르게 한다.
        Seed = (uint)(BitConverter.ToUInt16(lot.Id.ToByteArray()) * MasterSettings.MaxInspectors + inspector.Id),
        DefectRate = settings.VirtualWeb.DefectRate,
    }, inspector.OffsetMm);

    public bool IsEnded => _engine.IsEnded;
    public void Start() => _engine.Start();
    public void RequestStop() => _engine.RequestStop();
    public void Dispose() => _engine.Dispose();

    public bool TryTake(TimeSpan timeout, List<ResultItem> items)
    {
        if (_engine.Take((int)timeout.TotalMilliseconds) is not { } batch) return false;
        foreach (NativeMissedRange range in batch.Missed)
            items.Add(new MissedRange(range.FirstLine * _camera.LineMm, (range.FirstLine + range.LineCount) * _camera.LineMm, (MissedReason)range.Reason));
        foreach (NativeDefect d in batch.Defects)
        {
            // 픽셀 번호는 픽셀의 왼쪽 끝이 아니라 가운데를 가리키므로 반 픽셀을 더한다.
            items.Add(new Defect((DefectKind)d.Kind, _offsetMm + (d.CenterX + 0.5) * _camera.PixelMm, (d.CenterLine + 0.5) * _camera.LineMm,
                (d.Right - d.Left + 1) * _camera.PixelMm, (d.LastLine - d.FirstLine + 1) * _camera.LineMm,
                d.Area * _camera.PixelMm * _camera.LineMm, d.Contrast, d.Image));
        }
        return true;
    }

    public EngineStatus GetStatus()
    {
        NativeStatus status = _engine.GetStatus();
        return new(status.Position * _camera.LineMm, status.MissedLines * _camera.LineMm, status.WaitingFrames, status.InspectMs, status.Error);
    }

    public WebPreview? TakePreview()
    {
        byte[] pixels = new byte[PreviewWidth * _previewHeight];
        long firstLine = 0;
        return _engine.TakePreview(pixels, ref firstLine) ? new(pixels, PreviewWidth, _previewHeight, firstLine * _camera.LineMm) : null;
    }
}
