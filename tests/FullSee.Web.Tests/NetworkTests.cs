using System.IO;
using System.Net;
using System.Net.Sockets;
using FullSee.Web.Network;
using Xunit;

namespace FullSee.Web.Tests;

public sealed class NetworkTests
{
    private static readonly LotInfo Lot = new(Guid.NewGuid(), "시험", new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
    private static Defect NewDefect(double y) => new(DefectKind.Bright, 12.5, y, 1, 2, 1.5, 70, new byte[Defect.ImageSize * Defect.ImageSize]);

    internal static async Task WaitAsync(Func<bool> condition, int seconds = 15)
    {
        for (int i = 0; i < seconds * 50 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), "기다리던 상태가 되지 않았습니다");
    }

    private sealed class Received
    {
        private readonly List<(int Id, Guid Lot, ResultItem Item)> _items = [];
        public void Add(int id, Guid lot, ResultItem item) { lock (_items) _items.Add((id, lot, item)); }
        public (int Id, Guid Lot, ResultItem Item)[] Items { get { lock (_items) return [.. _items]; } }
        public double[] Positions(int id) => [.. Items.Where(i => i.Id == id).Select(i => ((Defect)i.Item).YMm)];
    }

    private static InspectorClient Connect(int id, int port, Outbox outbox, Action<LotInfo?>? changed = null) =>
        new(new(id, $"카메라 {id}", id * 100, 100), "127.0.0.1", port, outbox, () => InspectorStatus.Empty with { PositionMm = id }, changed ?? (_ => { }));

    [Fact]
    public async Task 모든_메시지가_그대로_전달된다()
    {
        Message[] messages =
        [
            new Hello(1, 8, "왼쪽", 1.5, 409.6, Guid.NewGuid()), new Welcome(5, Lot), new Welcome(0, null), new Rejected("이유"), new LotChanged(Lot), new LotChanged(null), new Ack(long.MaxValue),
            new StatusMessage(new(InspectorState.Running, Lot.Id, 1, 2, 3, 4, 5, 6, 7, "문제")),
        ];
        foreach (Message message in messages)
            Assert.Equal(message, await Protocol.ReadAsync(new MemoryStream(Protocol.Encode(message)), CancellationToken.None));

        Numbered[] items = [new(1, Lot.Id, NewDefect(3) with { Image = null }), new(2, Lot.Id, new MissedRange(1, 2, MissedReason.InspectionError)), new(3, Lot.Id, new LotEnd(9)), new(4, Lot.Id, NewDefect(4))];
        var read = Assert.IsType<ResultsMessage>(await Protocol.ReadAsync(new MemoryStream(Protocol.Encode(new ResultsMessage(items))), CancellationToken.None));
        Assert.Equal(items[..3], read.Items.Take(3));
        Assert.Equal(((Defect)items[3].Item).Image, ((Defect)read.Items[3].Item).Image);
    }

    [Fact]
    public async Task 잘못된_내용은_받지_않는다()
    {
        byte[] good = Protocol.Encode(new StatusMessage(InspectorStatus.Empty));
        foreach (int at in new[] { 0, 4, 11, 12 })
        {
            byte[] bad = [.. good];
            bad[at] = 0x7F;
            await Assert.ThrowsAsync<InvalidDataException>(() => Protocol.ReadAsync(new MemoryStream(bad), CancellationToken.None));
        }
    }

    [Fact]
    public async Task 여덟_대가_동시에_보내도_순서대로_모두_받는다()
    {
        var received = new Received();
        await using var server = new MasterServer(IPAddress.Loopback, 0, 8, received.Add);
        server.Start();
        Outbox[] boxes = [.. Enumerable.Range(1, 8).Select(_ => new Outbox())];
        InspectorClient[] clients = [.. boxes.Select((box, i) => Connect(i + 1, server.Port, box))];
        foreach (InspectorClient client in clients) client.Start();
        await Task.WhenAll(boxes.Select(box => Task.Run(() => { for (int i = 0; i < 2000; i++) box.Add(Lot.Id, NewDefect(i)); }, TestContext.Current.CancellationToken)));
        await WaitAsync(() => received.Items.Length == 16_000 && boxes.All(b => b.Count == 0));
        for (int id = 1; id <= 8; id++) Assert.Equal(Enumerable.Range(0, 2000).Select(i => (double)i), received.Positions(id));
        await WaitAsync(() => server.GetInspectors().All(i => i.IsConnected && i.Status.PositionMm == i.Id));
        foreach (InspectorClient client in clients) await client.DisposeAsync();
        await WaitAsync(() => server.GetInspectors().All(i => !i.IsConnected));
    }

    /// <summary>Inspector 와 Master 사이에서 연결을 마음대로 끊는다.</summary>
    private sealed class Cable(int target) : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private volatile bool _isCut;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Start() { _listener.Start(); _ = AcceptAsync(); }

        public void Cut()
        {
            _isCut = true;
            lock (_clients) { _clients.ForEach(c => c.Dispose()); _clients.Clear(); }
        }

        public void Restore() => _isCut = false;
        public void Dispose() { Cut(); _listener.Dispose(); }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    TcpClient near = await _listener.AcceptTcpClientAsync();
                    if (_isCut) { near.Dispose(); continue; }
                    var far = new TcpClient();
                    await far.ConnectAsync(IPAddress.Loopback, target);
                    lock (_clients) _clients.AddRange([near, far]);
                    _ = CopyAsync(near, far);
                    _ = CopyAsync(far, near);
                }
            }
            catch (Exception e) when (e is ObjectDisposedException or SocketException or InvalidOperationException) { }
        }

        private static async Task CopyAsync(TcpClient from, TcpClient to)
        {
            try { await from.GetStream().CopyToAsync(to.GetStream()); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            from.Dispose();
            to.Dispose();
        }
    }

    [Fact]
    public async Task 보내는_중에_여러_번_끊겨도_빠지거나_겹치지_않는다()
    {
        var received = new Received();
        await using var server = new MasterServer(IPAddress.Loopback, 0, 1, received.Add);
        server.Start();
        using var cable = new Cable(server.Port);
        cable.Start();
        var outbox = new Outbox();
        await using InspectorClient client = Connect(1, cable.Port, outbox);
        client.Start();
        const int Count = 6000;
        Task adding = Task.Run(async () =>
        {
            for (int i = 0; i < Count; i++)
            {
                outbox.Add(Lot.Id, NewDefect(i));
                if (i % 20 == 0) await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        }, TestContext.Current.CancellationToken);
        for (int i = 0; i < 3; i++)
        {
            int before = received.Items.Length;
            await WaitAsync(() => client.IsConnected && received.Items.Length > before);
            cable.Cut();
            await WaitAsync(() => !client.IsConnected);
            cable.Restore();
            if (i == 0) outbox.Add(Lot.Id, NewDefect(-1));
        }
        await adding;
        outbox.Add(Lot.Id, NewDefect(Count));
        await WaitAsync(() => received.Items.Length == Count + 2 && outbox.Count == 0);
        double[] positions = received.Positions(1);
        Assert.Equal(Count + 2, positions.Distinct().Count());
        Assert.Equal(Enumerable.Range(0, Count + 1).Select(i => (double)i), positions.Where(p => p >= 0));
    }

    [Fact]
    public async Task Master_를_다시_켜도_받지_못한_결과부터_이어서_받는다()
    {
        var first = new Received();
        var server = new MasterServer(IPAddress.Loopback, 0, 1, first.Add);
        server.Start();
        int port = server.Port;
        var outbox = new Outbox();
        await using InspectorClient client = Connect(1, port, outbox);
        client.Start();
        outbox.Add(Lot.Id, NewDefect(1));
        await WaitAsync(() => first.Items.Length == 1 && outbox.Count == 0);
        await server.DisposeAsync();
        await WaitAsync(() => !client.IsConnected);
        outbox.Add(Lot.Id, NewDefect(2));

        var second = new Received();
        await using var again = new MasterServer(IPAddress.Loopback, port, 1, second.Add);
        again.Start();
        await WaitAsync(() => second.Items.Length == 1);
        Assert.Equal([2.0], second.Positions(1));
    }

    [Fact]
    public async Task Lot_은_나중에_연결한_Inspector_도_받고_같은_번호는_하나만_연결된다()
    {
        await using var server = new MasterServer(IPAddress.Loopback, 0, 2, (_, _, _) => { });
        server.Start();
        server.SetLot(Lot);
        var lots = new List<LotInfo?>();
        await using InspectorClient client = Connect(1, server.Port, new(), lot => { lock (lots) lots.Add(lot); });
        client.Start();
        await WaitAsync(() => { lock (lots) return lots.Count == 1; });
        server.SetLot(null);
        await WaitAsync(() => { lock (lots) return lots.Count == 2; });
        Assert.Equal([Lot, null], lots);

        await using InspectorClient same = Connect(1, server.Port, new()), outside = Connect(3, server.Port, new());
        same.Start();
        outside.Start();
        await WaitAsync(() => same.Problem.Contains("이미 연결") && outside.Problem.Contains("1~2"));
        Assert.True(client.IsConnected);
        // 할 일이 없어도 연결은 유지된다.
        await Task.Delay(6000, TestContext.Current.CancellationToken);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public void 오래_밀리면_이미지부터_빼고_한도를_넘으면_센다()
    {
        var outbox = new Outbox(imageLimit: 2, itemLimit: 3);
        for (int i = 0; i < 5; i++) outbox.Add(Lot.Id, NewDefect(i));
        Assert.Equal((3, 2L), (outbox.Count, outbox.Lost));
        Assert.Equal([true, true, false], outbox.TakeWaiting(10).Select(n => ((Defect)n.Item).Image is not null));
    }
}
