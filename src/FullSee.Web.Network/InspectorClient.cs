using System.Diagnostics;
using System.Net.Sockets;

namespace FullSee.Web.Network;

public sealed record InspectorIdentity(int Id, string Name, double OffsetMm, double WidthMm);

/// <summary>Master 에 연결해 결과를 보낸다. 끊기면 다시 연결하고, 받지 못한 결과부터 이어서 보낸다.</summary>
/// <param name="getStatus">통신 작업에서 0.2초마다 부른다.</param>
/// <param name="lotChanged">Master 의 Lot. null 이면 정지. 다시 연결할 때마다 부르므로 같은 Lot 이 또 올 수 있다. 바로 반환해야 한다.</param>
public sealed class InspectorClient(InspectorIdentity identity, string host, int port, Outbox outbox,
    Func<InspectorStatus> getStatus, Action<LotInfo?> lotChanged) : IAsyncDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1), StatusInterval = TimeSpan.FromMilliseconds(200);
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;
    private volatile bool _isConnected;
    private volatile string _problem = "";

    public bool IsConnected => _isConnected;
    /// <summary>연결하지 못한 이유. 연결되면 비어 있다.</summary>
    public string Problem => _problem;

    public void Start() => _loop = Task.Run(RunAsync);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await TalkAsync().ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or SocketException or InvalidDataException or OperationCanceledException)
            {
                _problem = e is OperationCanceledException or EndOfStreamException ? "Master 와 연결이 끊겼습니다" : e.Message;
            }
            _isConnected = false;
            try { await Task.Delay(RetryDelay, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private async Task TalkAsync()
    {
        using var client = new TcpClient { NoDelay = true };
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(connection.Token))
        {
            limit.CancelAfter(Connection.Timeout);
            await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
        }
        var link = new Connection(client.GetStream(), connection.Token);
        await link.SendAsync(new Hello(Protocol.Version, identity.Id, identity.Name, identity.OffsetMm, identity.WidthMm, outbox.SessionId)).ConfigureAwait(false);
        Message answer = await link.ReceiveAsync().ConfigureAwait(false);
        if (answer is Rejected rejected) throw new InvalidDataException(rejected.Reason);
        if (answer is not Welcome welcome) throw new InvalidDataException("Master 의 대답이 잘못되었습니다");

        outbox.Rewind(welcome.Received);
        _problem = "";
        _isConnected = true;
        lotChanged(welcome.Lot);

        Task receiving = ReceiveAsync(link), sending = SendAsync(link, connection.Token);
        Task first = await Task.WhenAny(receiving, sending).ConfigureAwait(false);
        // 한쪽이 끊기면 다른 쪽도 멈춘 뒤에 다시 연결한다.
        await connection.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(receiving, sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await first.ConfigureAwait(false);
    }

    private async Task ReceiveAsync(Connection link)
    {
        while (true)
        {
            switch (await link.ReceiveAsync().ConfigureAwait(false))
            {
                case Ack ack: outbox.Acknowledge(ack.Received); break;
                case LotChanged changed: lotChanged(changed.Lot); break;
                case var other: throw new InvalidDataException($"Master 가 보낼 수 없는 메시지입니다: {other.GetType().Name}");
            }
        }
    }

    private async Task SendAsync(Connection link, CancellationToken cancellationToken)
    {
        long statusAt = 0;
        while (true)
        {
            List<Numbered> items = outbox.TakeWaiting(Protocol.MaxItems);
            if (items.Count > 0) await link.SendAsync(new ResultsMessage(items)).ConfigureAwait(false);
            if (statusAt == 0 || Stopwatch.GetElapsedTime(statusAt) >= StatusInterval)
            {
                statusAt = Stopwatch.GetTimestamp();
                await link.SendAsync(new StatusMessage(getStatus())).ConfigureAwait(false);
            }
            if (items.Count == 0) await outbox.WaitAsync(StatusInterval / 2, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>메시지를 주고받는 연결 하나. 정한 시간 동안 오가는 것이 없으면 끊긴 것으로 본다.</summary>
internal sealed class Connection(Stream stream, CancellationToken cancellationToken)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task SendAsync(Message message)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        await stream.WriteAsync(Protocol.Encode(message), limit.Token).ConfigureAwait(false);
    }

    public async Task<Message> ReceiveAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        return await Protocol.ReadAsync(stream, limit.Token).ConfigureAwait(false);
    }
}
