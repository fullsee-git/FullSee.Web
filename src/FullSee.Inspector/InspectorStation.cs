using System.Collections.Concurrent;
using System.Diagnostics;
using FullSee.Web.Network;

namespace FullSee.Inspector;

/// <summary>
/// Master 가 정한 Lot 을 검사하고 결과를 보낸다. 화면을 모른다.
/// Master 와 끊겨도 검사는 계속하고 결과를 보관했다가 다시 연결되면 보낸다.
/// </summary>
public sealed class InspectorStation : IAsyncDisposable
{
    private const int MaxRecent = 24;
    private readonly Func<LotInfo, IWebEngine> _createEngine;
    private readonly Outbox _outbox = new();
    private readonly InspectorClient _client;
    private readonly SemaphoreSlim _changed = new(0);
    private readonly ConcurrentQueue<Defect> _recent = new();
    private readonly Lock _speedSync = new();
    private readonly Task _loop;
    private volatile LotInfo? _wanted;
    private volatile InspectionRun? _run;
    private volatile string _startProblem = "";
    private volatile bool _isDisposing;
    private long _defects;
    private (long At, double PositionMm, double Speed) _speed;

    public InspectorStation(InspectorsSettings settings, InspectorSettings inspector, Func<LotInfo, IWebEngine> createEngine)
    {
        (Settings, Inspector, _createEngine) = (settings, inspector, createEngine);
        var identity = new InspectorIdentity(inspector.Id, inspector.Name, inspector.OffsetMm, settings.Camera.WidthPixels * settings.Camera.PixelMm);
        _client = new(identity, settings.MasterHost, settings.MasterPort, _outbox, GetStatus, OnLotChanged);
        _loop = Task.Run(FollowLotAsync);
    }

    public InspectorsSettings Settings { get; }
    public InspectorSettings Inspector { get; }
    public bool IsConnected => _client.IsConnected;
    public string ConnectionProblem => _client.Problem;
    /// <summary>검사 중이거나 마지막에 검사한 Lot.</summary>
    public LotInfo? Lot => _run?.Lot;
    public long DefectCount => Interlocked.Read(ref _defects);

    public void Open() => _client.Start();

    public WebPreview? TakePreview() => _run?.TakePreview();

    /// <summary>앞에 부른 뒤로 나온 불량. 너무 많으면 최근 것만 남는다.</summary>
    public bool TryTakeRecent(out Defect? defect) => _recent.TryDequeue(out defect);

    public InspectorStatus GetStatus()
    {
        InspectionRun? run = _run;
        EngineStatus engine = run?.GetStatus() ?? new(0, 0, 0, 0, "");
        // 멈추라고 하지 않았는데 끝났으면 카메라나 엔진의 오류이다.
        bool isStopped = run is null || run.IsEnded, isFaulted = _startProblem.Length > 0 || (isStopped && run is not null && _wanted?.Id == run.Lot.Id);
        string problem = _startProblem.Length > 0 ? _startProblem : engine.Error;
        if (isFaulted && problem.Length == 0) problem = "검사가 예기치 않게 멈췄습니다";
        return new(isFaulted ? InspectorState.Faulted : isStopped ? InspectorState.Idle : InspectorState.Running, run?.Lot.Id ?? Guid.Empty,
            engine.PositionMm, isStopped ? 0 : SpeedAt(engine.PositionMm), engine.MissedMm, engine.WaitingFrames, engine.InspectMs, _outbox.Count, _outbox.Lost, problem);
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposing = true;
        _changed.Release();
        await _loop.ConfigureAwait(false);
        // 마지막 결과를 보낼 시간을 잠깐 준다. Master 가 없으면 기다리지 않는다.
        long started = Stopwatch.GetTimestamp();
        while (_client.IsConnected && _outbox.Count > 0 && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3)) await Task.Delay(50).ConfigureAwait(false);
        await _client.DisposeAsync().ConfigureAwait(false);
    }

    private void OnLotChanged(LotInfo? lot)
    {
        _wanted = lot;
        _changed.Release();
    }

    /// <summary>Lot 을 바꾸는 일은 이 작업 하나만 한다. 앞 Lot 의 결과를 모두 넘긴 뒤에 다음 Lot 을 시작한다.</summary>
    private async Task FollowLotAsync()
    {
        Guid current = Guid.Empty;
        while (true)
        {
            await _changed.WaitAsync().ConfigureAwait(false);
            LotInfo? wanted = _isDisposing ? null : _wanted;
            // 다시 연결하면 같은 Lot 이 또 온다.
            if (wanted is null || wanted.Id != current)
            {
                if (_run is { } running) await running.DisposeAsync().ConfigureAwait(false);
                _startProblem = "";
                current = wanted?.Id ?? Guid.Empty;
                if (wanted is not null) Begin(wanted);
            }
            if (_isDisposing) return;
        }
    }

    private void Begin(LotInfo lot)
    {
        Interlocked.Exchange(ref _defects, 0);
        lock (_speedSync) _speed = default;
        IWebEngine? engine = null;
        try
        {
            engine = _createEngine(lot);
            _run = new(lot, engine, item => OnResult(lot.Id, item));
        }
        catch (Exception e)
        {
            // 시작하지 못해도 프로그램과 연결은 살려 두고 Master 에 이유를 알린다.
            engine?.Dispose();
            _run = null;
            _startProblem = e.Message;
        }
    }

    private void OnResult(Guid lotId, ResultItem item)
    {
        _outbox.Add(lotId, item);
        if (item is not Defect defect) return;
        Interlocked.Increment(ref _defects);
        _recent.Enqueue(defect);
        while (_recent.Count > MaxRecent) _recent.TryDequeue(out _);
    }

    /// <summary>1초 동안 움직인 거리로 구한 m/min.</summary>
    private double SpeedAt(double positionMm)
    {
        lock (_speedSync)
        {
            if (_speed.At == 0) _speed = (Stopwatch.GetTimestamp(), positionMm, 0);
            double seconds = Stopwatch.GetElapsedTime(_speed.At).TotalSeconds;
            if (seconds >= 1) _speed = (Stopwatch.GetTimestamp(), positionMm, (positionMm - _speed.PositionMm) / 1000 / seconds * 60);
            return _speed.Speed;
        }
    }
}
