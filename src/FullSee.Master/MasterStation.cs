using System.Net;
using FullSee.Web.Network;

namespace FullSee.Master;

/// <summary>Lot 을 시작하고 멈추며, Inspector 의 결과를 Lot 별 불량 맵에 모은다. 화면을 모른다.</summary>
public sealed class MasterStation : IAsyncDisposable
{
    /// <summary>메모리에 두는 Lot 수. 넘으면 가장 오래된 것부터 버린다.</summary>
    private const int MaxLots = 20;
    // 모든 Inspector 가 Lot 을 받고 준비할 시간을 준다. 늦으면 앞부분이 검사하지 못한 구간으로 표시된다.
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(1);

    private readonly MasterServer _server;
    private readonly Lock _sync = new();
    private readonly List<RollMap> _lots = [];

    public MasterStation(MasterSettings settings)
    {
        Settings = settings;
        _server = new(IPAddress.Parse(settings.Address), settings.Port, settings.InspectorCount, OnReceived);
    }

    public MasterSettings Settings { get; }
    public int Port => _server.Port;
    /// <summary>검사 중인 Lot. 정지했으면 null.</summary>
    public LotInfo? Running { get; private set; }
    public IReadOnlyList<RollMap> Lots { get { lock (_sync) return [.. _lots]; } }
    public IReadOnlyList<InspectorInfo> Inspectors => _server.GetInspectors();

    public void Open() => _server.Start();

    public RollMap StartLot(string name)
    {
        var lot = new LotInfo(Guid.NewGuid(), name, DateTimeOffset.UtcNow + StartDelay);
        RollMap map;
        lock (_sync) map = Add(lot);
        Running = lot;
        _server.SetLot(lot);
        return map;
    }

    public void StopLot()
    {
        Running = null;
        _server.SetLot(null);
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private void OnReceived(int inspectorId, Guid lotId, ResultItem item)
    {
        RollMap map;
        // Master 를 다시 켰으면 모르는 Lot 의 결과가 올 수 있다. 버리지 않고 따로 모은다.
        lock (_sync) map = _lots.Find(m => m.Lot.Id == lotId) ?? Add(new(lotId, "이전 Lot", DateTimeOffset.UtcNow));
        map.Add(inspectorId, item);
    }

    private RollMap Add(LotInfo lot)
    {
        var map = new RollMap(lot);
        _lots.Add(map);
        if (_lots.Count > MaxLots) _lots.RemoveAt(0);
        return map;
    }
}
