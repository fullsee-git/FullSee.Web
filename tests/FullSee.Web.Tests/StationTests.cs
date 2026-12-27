using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FullSee.Inspector;
using FullSee.Master;
using FullSee.Web.Controls;
using FullSee.Web.Vision.Cli;
using Xunit;

namespace FullSee.Web.Tests;

/// <summary>Master 와 Inspector 를 실제 통신과 C++ 엔진으로 이어 본다.</summary>
public sealed class StationTests
{
    private static InspectorsSettings Settings(int port, int count) => new InspectorsSettings
    {
        MasterPort = port,
        Camera = new() { WidthPixels = 4096, LinesPerFrame = 512, PixelMm = 0.1, LineMm = 0.1 },
        VirtualWeb = new() { SpeedMPerMin = 120, DefectRate = 1 },
        Inspectors = [.. Enumerable.Range(1, count).Select(id => new InspectorSettings(id, $"카메라 {id}", (id - 1) * 409.6))],
    }.Checked();

    private static InspectorStation Open(InspectorsSettings settings, int id)
    {
        InspectorSettings inspector = settings.Find(id);
        var station = new InspectorStation(settings, inspector, lot => NativeEngine.ForVirtualWeb(settings, inspector, lot));
        station.Open();
        return station;
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task 심은_불량이_Master_의_맵에_정확한_mm_위치로_나타난다()
    {
        await using var master = new MasterStation(new MasterSettings { Port = FreePort(), InspectorCount = 2, WebWidthMm = 819.2 }.Checked());
        master.Open();
        InspectorsSettings settings = Settings(master.Port, 2);
        await using InspectorStation first = Open(settings, 1), second = Open(settings, 2);
        await NetworkTests.WaitAsync(() => master.Inspectors.All(i => i.IsConnected));
        RollMap map = master.StartLot("시험");
        var defects = new List<MapDefect>();
        var missed = new List<MapMissed>();
        await NetworkTests.WaitAsync(() => { map.ReadNew(defects, missed); return defects.Count >= 40; });
        master.StopLot();
        await NetworkTests.WaitAsync(() => map.LengthOf(1) is not null && map.LengthOf(2) is not null);
        map.ReadNew(defects, missed);
        Assert.Empty(missed);

        foreach (InspectorSettings inspector in settings.Inspectors)
        {
            long end = (long)Math.Round(map.LengthOf(inspector.Id)!.Value / 0.1);
            var camera = new NativeVirtualCamera { Seed = (uint)(BitConverter.ToUInt16(map.Lot.Id.ToByteArray()) * 8 + inspector.Id), DefectRate = 1 };
            // 끝에 걸린 것은 잘릴 수 있으므로 빼고 비교한다.
            var planted = NativeWebEngine.Planted(4096, camera, 0, end).Where(p => p.LastLine < end)
                .Select(p => (X: inspector.OffsetMm + (p.Left + p.Right + 1) / 2.0 * 0.1, Y: (p.FirstLine + p.LastLine + 1) / 2.0 * 0.1)).ToList();
            Defect[] found = [.. defects.Where(d => d.InspectorId == inspector.Id).Select(d => d.Defect)];
            Assert.InRange(found.Length, planted.Count, planted.Count + 1);
            Assert.All(planted, p => Assert.Contains(found, d => Math.Abs(d.XMm - p.X) < 0.06 && Math.Abs(d.YMm - p.Y) < 0.06));
        }
    }

    [Fact]
    public async Task 검사를_시작하지_못하면_Master_에_이유를_알리고_다음_Lot_은_검사한다()
    {
        await using var master = new MasterStation(new MasterSettings { Port = FreePort(), InspectorCount = 1 }.Checked());
        master.Open();
        InspectorsSettings settings = Settings(master.Port, 1);
        bool fails = true;
        await using var station = new InspectorStation(settings, settings.Find(1),
            lot => fails ? throw new InvalidOperationException("카메라 없음") : NativeEngine.ForVirtualWeb(settings, settings.Find(1), lot));
        station.Open();
        master.StartLot("실패");
        await NetworkTests.WaitAsync(() => master.Inspectors[0].Status is { State: InspectorState.Faulted, Problem: "카메라 없음" });
        fails = false;
        RollMap map = master.StartLot("성공");
        await NetworkTests.WaitAsync(() => master.Inspectors[0].Status is { State: InspectorState.Running, PositionMm: > 0, Problem: "" } s && s.LotId == map.Lot.Id);
    }

    [Fact]
    public void 화면에_불량_맵과_상태가_보인다() => RunOnScreen(async () =>
    {
        var master = new MasterStation(new MasterSettings { Port = FreePort(), InspectorCount = 3, WebWidthMm = 1228.8 }.Checked());
        master.Open();
        InspectorsSettings settings = Settings(master.Port, 2);
        InspectorStation first = Open(settings, 1), second = Open(settings, 2);
        var viewModel = new Master.ViewModels.MainViewModel(master);
        var window = new Master.MainWindow(master, viewModel) { AsksBeforeClosing = false };
        var inspectorViewModel = new Inspector.ViewModels.MainViewModel(first);
        var inspectorWindow = new Inspector.MainWindow(first, inspectorViewModel) { AsksBeforeClosing = false };
        window.Show();
        inspectorWindow.Show();
        await NetworkTests.WaitAsync(() => viewModel.ConnectedCount == 2);
        Assert.Equal("정지", viewModel.Inspectors[0].StateText);

        viewModel.StartCommand.Execute(null);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        await NetworkTests.WaitAsync(() => viewModel.DefectCount >= 30 && inspectorViewModel.Preview is not null && inspectorViewModel.Recent.Count > 5);
        Assert.Equal(["검사 중", "검사 중", "연결 대기"], viewModel.Inspectors.Select(i => i.StateText));
        Assert.Equal(viewModel.DefectCount, viewModel.DarkCount + viewModel.BrightCount);

        // 목록에서 고르면 맵에서도 고른 것이 된다.
        MapDefect chosen = viewModel.Recent[3];
        viewModel.SelectedRow = chosen;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Same(chosen, ((DefectMap)window.FindName("Map")).Selected);
        SaveScreen(window, "master");
        SaveScreen(inspectorWindow, "inspector");

        await second.DisposeAsync();
        await NetworkTests.WaitAsync(() => viewModel.Inspectors[1].StateText == "연결 끊김");
        viewModel.StopCommand.Execute(null);
        await NetworkTests.WaitAsync(() => inspectorViewModel.StateText == "정지");
        await CloseAsync(inspectorWindow);
        await CloseAsync(window);
    });

    [Fact]
    public void 불량이_십만_개여도_맵을_빨리_그린다() => RunOnScreen(async () =>
    {
        var random = new Random(1);
        List<MapDefect> defects = [.. Enumerable.Range(0, 100_000).Select(_ => new MapDefect(1, new(DefectKind.Dark, random.NextDouble() * 800, random.NextDouble() * 1e6, 1, 1, 1, 50, null)))];
        var scene = new MapScene(defects, [new(1, new(5e5, 5.2e5, MissedReason.NotGrabbed))], [new(1, 0, 800, 1e6)], 800, 0, 1e6);
        var map = new DefectMap();
        var window = new Window { Width = 900, Height = 900, Content = map };
        window.Resources.MergedDictionaries.Add(new() { Source = new("/FullSee.Web.Controls;component/Theme.xaml", UriKind.Relative) });
        window.Show();
        var times = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            map.Scene = scene with { };
            map.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        window.Close();
        double typical = times.Order().ElementAt(10);
        TestContext.Current.TestOutputHelper?.WriteLine($"10만 개 그리기 {typical:0.0} ms");
        Assert.True(typical < 50, $"{typical:0.0} ms");
    });

    private static async Task CloseAsync(Window window)
    {
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static void SaveScreen(Window window, string name)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (DrawingContext drawing = visual.RenderOpen())
        {
            var area = new Rect(content.RenderSize);
            drawing.DrawRectangle(window.Background, null, area);
            drawing.DrawRectangle(new VisualBrush(content), null, area);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string folder = Path.Combine(AppContext.BaseDirectory, "TestResults");
        Directory.CreateDirectory(folder);
        using FileStream file = File.Create(Path.Combine(folder, $"{name}.png"));
        encoder.Save(file);
    }

    /// <summary>WPF 는 STA 스레드와 Dispatcher 가 필요하다.</summary>
    private static void RunOnScreen(Func<Task> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await test(); }
                catch (Exception e) { error = e; }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Throw(error);
    }
}
