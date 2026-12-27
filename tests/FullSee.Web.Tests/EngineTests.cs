using System.Diagnostics;
using FullSee.Web.Vision.Cli;
using Xunit;

namespace FullSee.Web.Tests;

/// <summary>가상 카메라가 심은 불량과 C++ 엔진이 찾은 불량을 비교한다.</summary>
public sealed class EngineTests(ITestOutputHelper output)
{
    private const int Width = 4096, Lines = 1024;

    private static NativeEngineSettings Settings(int workers = 3, int width = Width) => new()
    {
        Width = width, LinesPerFrame = Lines, BufferCount = 12, WorkerCount = workers, PreviewWidth = 256, PreviewHeight = 64,
        DarkThreshold = 30, BrightThreshold = 30, MinArea = 9, MaxDefectsPerFrame = 200,
    };

    private static List<NativeBatch> TakeAll(NativeWebEngine engine)
    {
        var batches = new List<NativeBatch>();
        while (!engine.IsEnded)
            if (engine.Take(1000) is { } batch) batches.Add(batch);
        return batches;
    }

    [Fact]
    public void 심은_불량을_프레임에_걸친_것까지_정확한_위치에서_하나씩_찾는다()
    {
        var camera = new NativeVirtualCamera { LinesPerSecond = 0, LineLimit = 300 * Lines, Seed = 7, DefectRate = 1 };
        NativePlantedDefect[] planted = NativeWebEngine.Planted(Width, camera, 0, camera.LineLimit);
        Assert.Contains(planted, p => p.FirstLine / Lines != p.LastLine / Lines);
        using NativeWebEngine engine = NativeWebEngine.WithVirtualCamera(Settings(), camera);
        engine.Start();
        List<NativeBatch> batches = TakeAll(engine);

        var expected = planted.Select(p => (p.FirstLine, p.LastLine, p.Left, p.Right, Kind: p.Shape == 1 ? 1 : 0)).Order().ToList();
        var found = batches.SelectMany(b => b.Defects).Select(d => (d.FirstLine, d.LastLine, d.Left, d.Right, d.Kind)).Order().ToList();
        Assert.Equal(expected, found);
        Assert.All(batches, b => Assert.Empty(b.Missed));
        Assert.Equal(batches.Select(b => b.EndLine).Order(), batches.Select(b => b.EndLine));
        Assert.Equal("", engine.GetStatus().Error);
    }

    [Fact]
    public void 결과를_늦게_꺼내도_위치가_빠짐없이_이어진다()
    {
        // 실제 속도로 흐르는 롤은 기다려 주지 않는다. 검사한 줄과 못 한 줄을 더하면 전체가 되어야 한다.
        long start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000 - 200_000;
        var camera = new NativeVirtualCamera { LinesPerSecond = 200_000, StartUnixMicros = start, LineLimit = 400 * Lines, Seed = 3, DefectRate = 0.5 };
        using NativeWebEngine engine = NativeWebEngine.WithVirtualCamera(Settings(), camera);
        engine.Start();
        List<NativeBatch> batches = TakeAll(engine);
        NativeStatus status = engine.GetStatus();

        // 0.2초 늦게 시작했으므로 앞부분은 찍지 못한 구간이다.
        NativeMissedRange first = batches[0].Missed.Single();
        Assert.Equal((0L, 0), (first.FirstLine, first.Reason));
        Assert.True(first.LineCount >= 39 * Lines, $"{first.LineCount}");
        Assert.Equal(status.Position, status.Frames * Lines + status.MissedLines);
        Assert.Equal(status.MissedLines, batches.SelectMany(b => b.Missed).Sum(m => m.LineCount));
        Assert.Equal(status.Position, batches[^1].EndLine);
    }

    [Fact]
    public void 불량이_한도를_넘으면_검사하지_못한_구간으로_알린다()
    {
        NativeEngineSettings settings = Settings();
        // 소재의 무늬까지 불량으로 보게 해 불량이 넘치게 한다.
        (settings.DarkThreshold, settings.BrightThreshold, settings.MinArea) = (3, 3, 1);
        using NativeWebEngine engine = NativeWebEngine.WithVirtualCamera(settings, new() { LinesPerSecond = 0, LineLimit = 5 * Lines, Seed = 1, DefectRate = 0 });
        engine.Start();
        NativeMissedRange[] missed = [.. TakeAll(engine).SelectMany(b => b.Missed)];
        Assert.Equal(5, missed.Length);
        Assert.All(missed, m => Assert.Equal((1, (long)Lines), (m.Reason, m.LineCount)));
    }

    [Fact]
    public void 결과를_꺼내지_않고_닫아도_멈추지_않는다()
    {
        NativeWebEngine engine = NativeWebEngine.WithVirtualCamera(Settings(), new() { LinesPerSecond = 0, Seed = 1, DefectRate = 1 });
        engine.Start();
        Thread.Sleep(300);
        engine.Dispose();
        Assert.Throws<ObjectDisposedException>(() => engine.GetStatus());
    }

    [Fact]
    public void 잘못된_설정은_이유를_알린다()
    {
        NativeEngineSettings settings = Settings();
        settings.BufferCount = 2;
        var error = Assert.Throws<InvalidOperationException>(() => NativeWebEngine.WithVirtualCamera(settings, new() { DefectRate = 0 }));
        Assert.Contains("버퍼", error.Message);
    }

    [Fact]
    public void 검사_속도를_잰다()
    {
        var camera = new NativeVirtualCamera { LinesPerSecond = 0, LineLimit = 2000 * Lines, Seed = 5, DefectRate = 0.3 };
        using NativeWebEngine engine = NativeWebEngine.WithVirtualCamera(Settings(2, 8192), camera);
        long started = Stopwatch.GetTimestamp();
        engine.Start();
        TakeAll(engine);
        double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        NativeStatus status = engine.GetStatus();
        output.WriteLine($"8192 x {status.Position:N0}줄, {seconds:0.00}초, {8192.0 * status.Position / seconds / 1e6:N0} MB/s, 프레임당 검사 {status.InspectMs:0.00} ms");
        // 기본 설정(60 m/min, 0.05 mm)은 164 MB/s 이다.
        Assert.True(8192.0 * status.Position / seconds > 164e6);
    }
}
