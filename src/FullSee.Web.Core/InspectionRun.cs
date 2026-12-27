namespace FullSee.Web;

/// <summary>검사 엔진. 위치는 모두 롤의 mm 로 바꿔서 낸다.</summary>
public interface IWebEngine : IDisposable
{
    void Start();
    /// <summary>바로 반환한다. 이미 찍은 영상의 결과는 IsEnded 가 될 때까지 TryTake 로 나온다.</summary>
    void RequestStop();
    /// <summary>결과가 없으면 timeout 까지 기다린다.</summary>
    bool TryTake(TimeSpan timeout, List<ResultItem> items);
    bool IsEnded { get; }
    EngineStatus GetStatus();
    /// <summary>앞에 받은 뒤로 새 화면용 영상이 없으면 null.</summary>
    WebPreview? TakePreview();
}

public sealed record EngineStatus(double PositionMm, double MissedMm, int WaitingFrames, double InspectMs, string Error);

/// <summary>한 프레임을 줄인 흑백 영상.</summary>
public sealed record WebPreview(byte[] Pixels, int Width, int Height, double StartMm);

/// <summary>Lot 하나의 검사. 엔진의 결과를 받아 넘긴다. 받는 쪽은 바로 반환해야 한다.</summary>
public sealed class InspectionRun : IAsyncDisposable
{
    private readonly IWebEngine _engine;
    private readonly Action<ResultItem> _sink;
    private readonly Task _loop;
    private readonly Lock _sync = new();
    private EngineStatus _last = new(0, 0, 0, 0, "");
    private bool _isDisposed;

    public InspectionRun(LotInfo lot, IWebEngine engine, Action<ResultItem> sink)
    {
        (Lot, _engine, _sink) = (lot, engine, sink);
        engine.Start();
        _loop = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public LotInfo Lot { get; }

    /// <summary>결과를 모두 넘겼다. 정지하지 않았는데 끝났으면 오류이다.</summary>
    public bool IsEnded => _loop.IsCompleted;

    public EngineStatus GetStatus()
    {
        lock (_sync)
        {
            if (!_isDisposed) _last = _engine.GetStatus();
            return _loop.Exception is { } e ? _last with { Error = e.InnerException!.Message } : _last;
        }
    }

    public WebPreview? TakePreview()
    {
        lock (_sync) return _isDisposed ? null : _engine.TakePreview();
    }

    /// <summary>촬상을 멈추고, 이미 찍은 영상의 결과까지 모두 넘긴 뒤에 반환한다.</summary>
    public async Task StopAsync()
    {
        lock (_sync)
        {
            if (!_isDisposed) _engine.RequestStop();
        }
        await _loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        lock (_sync)
        {
            if (_isDisposed) return;
            _last = _engine.GetStatus();
            _isDisposed = true;
            _engine.Dispose();
        }
    }

    private void Run()
    {
        var items = new List<ResultItem>();
        while (!_engine.IsEnded)
        {
            items.Clear();
            if (_engine.TryTake(TimeSpan.FromMilliseconds(200), items)) items.ForEach(_sink);
        }
        _sink(new LotEnd(_engine.GetStatus().PositionMm));
    }
}
