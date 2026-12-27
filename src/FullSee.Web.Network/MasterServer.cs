using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace FullSee.Web.Network;

/// <summary>화면에 보일 Inspector 하나. 한 번도 연결하지 않았으면 Name 이 비어 있다.</summary>
public sealed record InspectorInfo(int Id, string Name, double OffsetMm, double WidthMm, bool IsConnected, InspectorStatus Status);

/// <summary>Inspector 의 연결을 받아 Lot 의 시작과 정지를 알리고 결과를 모은다. 결과는 끊겼다 이어져도 한 번씩만 넘긴다.</summary>
/// <param name="received">Inspector 번호, Lot, 결과. 통신 작업에서 부르며 Inspector 마다 보낸 순서대로 온다. 바로 반환해야 한다.</param>
public sealed class MasterServer(IPAddress address, int port, int inspectorCount, Action<int, Guid, ResultItem> received) : IAsyncDisposable
{
    private sealed class Link(int id)
    {
        public InspectorInfo Info = new(id, "", 0, 0, false, InspectorStatus.Empty);
        public Guid SessionId;
        public long Received;
        public Peer? Peer;
    }

    /// <summary>연결 하나. 보내는 것은 Outgoing 에 넣은 순서대로 한 작업이 보낸다.</summary>
    private sealed class Peer(CancellationTokenSource stop)
    {
        public Channel<Message> Outgoing { get; } = Channel.CreateUnbounded<Message>(new() { SingleReader = true });
        public void Close() => stop.Cancel();
    }

    private static readonly TimeSpan AckInterval = TimeSpan.FromSeconds(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(address, port);
    // 연결 목록, Lot, 받은 번호를 함께 지킨다.
    private readonly Lock _sync = new();
    private readonly Link[] _links = [.. Enumerable.Range(1, inspectorCount).Select(id => new Link(id))];
    private readonly HashSet<Task> _talks = [];
    private LotInfo? _lot;
    private Task _loop = Task.CompletedTask;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>포트를 이미 쓰고 있으면 SocketException.</summary>
    public void Start()
    {
        _listener.ExclusiveAddressUse = true;
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public IReadOnlyList<InspectorInfo> GetInspectors()
    {
        lock (_sync) return [.. _links.Select(l => l.Info)];
    }

    /// <summary>모든 Inspector 에 새 Lot 을 알린다. null 이면 정지. 나중에 연결한 Inspector 도 지금의 Lot 을 받는다.</summary>
    public void SetLot(LotInfo? lot)
    {
        lock (_sync)
        {
            _lot = lot;
            foreach (Link link in _links) link.Peer?.Outgoing.Writer.TryWrite(new LotChanged(lot));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        await _loop.ConfigureAwait(false);
        Task[] talks;
        lock (_sync) talks = [.. _talks];
        await Task.WhenAll(talks).ConfigureAwait(false);
        _listener.Dispose();
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (SocketException) { continue; }
            lock (_sync)
            {
                Task talk = Task.Run(() => TalkAsync(client));
                _talks.Add(talk);
                _ = talk.ContinueWith(t => { lock (_sync) _talks.Remove(t); }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        using TcpClient owned = client;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var peer = new Peer(stop);
        Link? link = null;
        try
        {
            client.NoDelay = true;
            var connection = new Connection(client.GetStream(), stop.Token);
            if (await connection.ReceiveAsync().ConfigureAwait(false) is not Hello hello) return;
            (link, string problem) = Join(hello, peer);
            if (link is null)
            {
                await connection.SendAsync(new Rejected(problem)).ConfigureAwait(false);
                return;
            }
            Task receiving = ReceiveAsync(connection, link, peer), sending = SendAsync(connection, link, peer, stop.Token);
            await Task.WhenAny(receiving, sending).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(receiving, sending).ConfigureAwait(false);
        }
        // 연결 하나의 문제는 그 연결만 끊는다. Inspector 가 다시 연결한다.
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or OperationCanceledException) { }
        finally
        {
            lock (_sync)
            {
                if (link is not null && link.Peer == peer)
                {
                    link.Peer = null;
                    link.Info = link.Info with { IsConnected = false };
                }
            }
        }
    }

    private (Link? Link, string Problem) Join(Hello hello, Peer peer)
    {
        if (hello.Version != Protocol.Version) return (null, $"통신 버전이 다릅니다 (Master {Protocol.Version}, Inspector {hello.Version})");
        if (hello.InspectorId < 1 || hello.InspectorId > _links.Length) return (null, $"Inspector 번호 {hello.InspectorId} 는 1~{_links.Length} 이어야 합니다");
        if (!(hello.WidthMm > 0)) return (null, "카메라의 폭이 잘못되었습니다");
        lock (_sync)
        {
            Link link = _links[hello.InspectorId - 1];
            if (link.Peer is not null)
            {
                if (link.SessionId != hello.SessionId) return (null, $"Inspector {hello.InspectorId} 이(가) 이미 연결되어 있습니다");
                // 같은 프로그램이 다시 연결했으면 앞의 연결은 끊긴 것이다.
                link.Peer.Close();
            }
            if (link.SessionId != hello.SessionId) (link.SessionId, link.Received) = (hello.SessionId, 0);
            link.Peer = peer;
            link.Info = new(hello.InspectorId, hello.Name, hello.OffsetMm, hello.WidthMm, true, link.Info.Status);
            peer.Outgoing.Writer.TryWrite(new Welcome(link.Received, _lot));
            return (link, "");
        }
    }

    private async Task ReceiveAsync(Connection connection, Link link, Peer peer)
    {
        while (true)
        {
            Message message = await connection.ReceiveAsync().ConfigureAwait(false);
            lock (_sync)
            {
                // 같은 Inspector 가 새로 연결했으면 앞의 연결로 온 것은 버린다. 새 연결로 다시 온다.
                if (link.Peer != peer) return;
                switch (message)
                {
                    case StatusMessage status: link.Info = link.Info with { Status = status.Status }; break;
                    case ResultsMessage results:
                        foreach (Numbered item in results.Items)
                        {
                            if (item.Number <= link.Received) continue;
                            received(link.Info.Id, item.LotId, item.Item);
                            link.Received = item.Number;
                        }
                        peer.Outgoing.Writer.TryWrite(new Ack(link.Received));
                        break;
                    default: throw new InvalidDataException($"Inspector 가 보낼 수 없는 메시지입니다: {message.GetType().Name}");
                }
            }
        }
    }

    private async Task SendAsync(Connection connection, Link link, Peer peer, CancellationToken cancellationToken)
    {
        ChannelReader<Message> outgoing = peer.Outgoing.Reader;
        Task<bool> ready = outgoing.WaitToReadAsync(cancellationToken).AsTask();
        while (true)
        {
            if (await Task.WhenAny(ready, Task.Delay(AckInterval, cancellationToken)).ConfigureAwait(false) == ready)
            {
                await ready.ConfigureAwait(false);
                while (outgoing.TryRead(out Message? message)) await connection.SendAsync(message).ConfigureAwait(false);
                ready = outgoing.WaitToReadAsync(cancellationToken).AsTask();
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            long number;
            lock (_sync) number = link.Received;
            await connection.SendAsync(new Ack(number)).ConfigureAwait(false);
        }
    }
}
