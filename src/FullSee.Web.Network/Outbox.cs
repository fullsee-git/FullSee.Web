namespace FullSee.Web.Network;

/// <summary>
/// Master 가 받았다고 할 때까지 결과를 보관한다. 검사 스레드는 여기에 넣기만 하고 통신을 기다리지 않는다.
/// 메모리에만 두므로 Inspector 를 끄면 보내지 못한 결과는 사라진다.
/// </summary>
/// <param name="imageLimit">이보다 많이 밀리면 불량 이미지를 빼고 위치만 보관한다. 이미지 하나가 4KB 이다.</param>
/// <param name="itemLimit">이보다 많이 밀리면 버리고 센다.</param>
public sealed class Outbox(int imageLimit = 20_000, int itemLimit = 1_000_000)
{
    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _added = new(0, 1);
    private Queue<Numbered> _waiting = new(), _sent = new();
    private long _number, _lost;

    public Guid SessionId { get; } = Guid.NewGuid();
    public int Count { get { lock (_sync) return _waiting.Count + _sent.Count; } }
    public long Lost { get { lock (_sync) return _lost; } }

    public void Add(Guid lotId, ResultItem item)
    {
        lock (_sync)
        {
            int count = _waiting.Count + _sent.Count;
            if (count >= itemLimit)
            {
                _lost++;
                return;
            }
            if (count >= imageLimit && item is Defect { Image: not null } defect) item = defect with { Image = null };
            _waiting.Enqueue(new(++_number, lotId, item));
            if (_added.CurrentCount == 0) _added.Release();
        }
    }

    /// <summary>아직 보내지 않은 것을 최대 max 개 꺼낸다. 받았다고 할 때까지는 계속 보관한다.</summary>
    internal List<Numbered> TakeWaiting(int max)
    {
        lock (_sync)
        {
            var items = new List<Numbered>(Math.Min(max, _waiting.Count));
            while (items.Count < max && _waiting.TryDequeue(out Numbered item))
            {
                items.Add(item);
                _sent.Enqueue(item);
            }
            return items;
        }
    }

    /// <summary>새 결과가 들어오거나 timeout 이 지나면 반환한다.</summary>
    internal Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _added.WaitAsync(timeout, cancellationToken);

    internal void Acknowledge(long received)
    {
        lock (_sync)
        {
            while (_sent.TryPeek(out Numbered item) && item.Number <= received) _sent.Dequeue();
        }
    }

    /// <summary>다시 연결했을 때 부른다. received 까지는 버리고 나머지를 처음부터 다시 보낸다.</summary>
    internal void Rewind(long received)
    {
        lock (_sync)
        {
            _waiting = new(_sent.Concat(_waiting).Where(i => i.Number > received));
            _sent = new();
        }
    }
}
