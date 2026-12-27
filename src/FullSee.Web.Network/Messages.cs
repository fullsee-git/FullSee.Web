using System.Buffers.Binary;
using System.Text;

namespace FullSee.Web.Network;

public abstract record Message;

// Inspector -> Master
/// <param name="SessionId">Inspector 를 켤 때마다 새로 정한다. 같으면 결과 번호가 이어진다.</param>
public sealed record Hello(int Version, int InspectorId, string Name, double OffsetMm, double WidthMm, Guid SessionId) : Message;
public sealed record ResultsMessage(IReadOnlyList<Numbered> Items) : Message;
public sealed record StatusMessage(InspectorStatus Status) : Message;

// Master -> Inspector
/// <param name="Received">이 번호까지는 이미 받았다. 처음 보는 Inspector 이면 0.</param>
public sealed record Welcome(long Received, LotInfo? Lot) : Message;
public sealed record Rejected(string Reason) : Message;
/// <summary>Lot 이 null 이면 정지한다.</summary>
public sealed record LotChanged(LotInfo? Lot) : Message;
/// <summary>이 번호까지 받았다. 보낼 것이 없어도 1초마다 보내 연결을 확인한다.</summary>
public sealed record Ack(long Received) : Message;

/// <summary>번호를 매긴 결과. 번호는 1부터 하나씩 늘어난다.</summary>
public readonly record struct Numbered(long Number, Guid LotId, ResultItem Item);

/// <summary>
/// 메시지 형식: 표식(4) 종류(4) 길이(4) 내용. 모두 little endian.
/// 받은 값은 믿지 않고 길이와 범위를 확인한다. 어긋나면 InvalidDataException 을 던지고 연결을 끊는다.
/// </summary>
public static class Protocol
{
    /// <summary>형식을 바꾸면 올린다. Master 와 Inspector 가 다르면 연결하지 않는다.</summary>
    public const int Version = 1;
    public const int MaxItems = 128;
    private const int HeaderSize = 12, MaxLength = 4 * 1024 * 1024, MaxTextBytes = 4096;
    private const uint Mark = 0x31575346;   // "FSW1"
    private const int ImageBytes = Defect.ImageSize * Defect.ImageSize;

    private enum Kind { Hello = 1, Results, Status, Welcome = 11, Rejected, LotChanged, Ack }
    private enum ItemKind : byte { Defect = 1, Missed, LotEnd }

    public static byte[] Encode(Message message)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[HeaderSize]);
        Kind kind = Write(writer, message);
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Mark);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), (int)kind);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length - HeaderSize);
        return bytes;
    }

    /// <summary>메시지 하나를 읽는다. 상대가 끊었으면 EndOfStreamException.</summary>
    public static async Task<Message> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Mark) throw new InvalidDataException("FullSee.Web 의 메시지가 아닙니다");
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
        if (length is < 0 or > MaxLength) throw new InvalidDataException($"메시지 길이가 잘못되었습니다: {length}");
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return Decode((Kind)BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)), body);
    }

    private static Message Decode(Kind kind, byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body));
        try
        {
            Message message = kind switch
            {
                Kind.Hello => new Hello(reader.ReadInt32(), reader.ReadInt32(), ReadText(reader), ReadNumber(reader), ReadNumber(reader), ReadGuid(reader)),
                Kind.Results => ReadResults(reader),
                Kind.Status => new StatusMessage(new(ReadEnum<InspectorState>(reader.ReadByte()), ReadGuid(reader), ReadNumber(reader), ReadNumber(reader), ReadNumber(reader),
                    reader.ReadInt32(), ReadNumber(reader), reader.ReadInt32(), reader.ReadInt64(), ReadText(reader))),
                Kind.Welcome => new Welcome(reader.ReadInt64(), ReadLot(reader)),
                Kind.Rejected => new Rejected(ReadText(reader)),
                Kind.LotChanged => new LotChanged(ReadLot(reader)),
                Kind.Ack => new Ack(reader.ReadInt64()),
                _ => throw new InvalidDataException($"모르는 메시지입니다: {(int)kind}"),
            };
            if (reader.BaseStream.Position != body.Length) throw new InvalidDataException($"메시지 {kind} 의 길이가 맞지 않습니다");
            return message;
        }
        catch (EndOfStreamException e) { throw new InvalidDataException($"메시지 {kind} 가 중간에 끝났습니다", e); }
    }

    private static Kind Write(BinaryWriter writer, Message message)
    {
        switch (message)
        {
            case Hello m:
                writer.Write(m.Version);
                writer.Write(m.InspectorId);
                WriteText(writer, m.Name);
                writer.Write(m.OffsetMm);
                writer.Write(m.WidthMm);
                writer.Write(m.SessionId.ToByteArray());
                return Kind.Hello;
            case ResultsMessage m:
                writer.Write(m.Items.Count);
                foreach (Numbered item in m.Items) WriteItem(writer, item);
                return Kind.Results;
            case StatusMessage { Status: var s }:
                writer.Write((byte)s.State);
                writer.Write(s.LotId.ToByteArray());
                writer.Write(s.PositionMm);
                writer.Write(s.SpeedMPerMin);
                writer.Write(s.MissedMm);
                writer.Write(s.WaitingFrames);
                writer.Write(s.InspectMs);
                writer.Write(s.Unsent);
                writer.Write(s.Lost);
                WriteText(writer, s.Problem);
                return Kind.Status;
            case Welcome m:
                writer.Write(m.Received);
                WriteLot(writer, m.Lot);
                return Kind.Welcome;
            case Rejected m:
                WriteText(writer, m.Reason);
                return Kind.Rejected;
            case LotChanged m:
                WriteLot(writer, m.Lot);
                return Kind.LotChanged;
            case Ack m:
                writer.Write(m.Received);
                return Kind.Ack;
            default: throw new ArgumentException($"보낼 수 없는 메시지입니다: {message.GetType().Name}", nameof(message));
        }
    }

    private static void WriteItem(BinaryWriter writer, Numbered numbered)
    {
        writer.Write(numbered.Number);
        writer.Write(numbered.LotId.ToByteArray());
        switch (numbered.Item)
        {
            case Defect d:
                writer.Write((byte)ItemKind.Defect);
                writer.Write((byte)d.Kind);
                writer.Write(d.XMm);
                writer.Write(d.YMm);
                writer.Write(d.WidthMm);
                writer.Write(d.LengthMm);
                writer.Write(d.AreaMm2);
                writer.Write(d.Contrast);
                writer.Write(d.Image is not null);
                if (d.Image is not null) writer.Write(d.Image.Length == ImageBytes ? d.Image : throw new ArgumentException("불량 이미지의 크기가 다릅니다"));
                break;
            case MissedRange m:
                writer.Write((byte)ItemKind.Missed);
                writer.Write(m.StartMm);
                writer.Write(m.EndMm);
                writer.Write((byte)m.Reason);
                break;
            case LotEnd e:
                writer.Write((byte)ItemKind.LotEnd);
                writer.Write(e.LengthMm);
                break;
            default: throw new ArgumentException($"보낼 수 없는 결과입니다: {numbered.Item.GetType().Name}", nameof(numbered));
        }
    }

    private static ResultsMessage ReadResults(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > MaxItems) throw new InvalidDataException($"결과 수가 잘못되었습니다: {count}");
        var items = new Numbered[count];
        for (int i = 0; i < count; i++) items[i] = new(reader.ReadInt64(), ReadGuid(reader), ReadItem(reader));
        return new(items);
    }

    private static ResultItem ReadItem(BinaryReader reader) => (ItemKind)reader.ReadByte() switch
    {
        ItemKind.Defect => new Defect(ReadEnum<DefectKind>(reader.ReadByte()), ReadNumber(reader), ReadNumber(reader), ReadNumber(reader), ReadNumber(reader),
            ReadNumber(reader), reader.ReadInt32(), reader.ReadBoolean() ? ReadBytes(reader, ImageBytes) : null),
        ItemKind.Missed => new MissedRange(ReadNumber(reader), ReadNumber(reader), ReadEnum<MissedReason>(reader.ReadByte())),
        ItemKind.LotEnd => new LotEnd(ReadNumber(reader)),
        var kind => throw new InvalidDataException($"모르는 결과입니다: {(byte)kind}"),
    };

    private static void WriteLot(BinaryWriter writer, LotInfo? lot)
    {
        writer.Write(lot is not null);
        if (lot is null) return;
        writer.Write(lot.Id.ToByteArray());
        WriteText(writer, lot.Name);
        writer.Write(lot.StartsAt.UtcTicks);
    }

    private static LotInfo? ReadLot(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;
        (Guid id, string name, long ticks) = (ReadGuid(reader), ReadText(reader), reader.ReadInt64());
        if (ticks < DateTimeOffset.MinValue.Ticks || ticks > DateTimeOffset.MaxValue.Ticks) throw new InvalidDataException("Lot 의 시각이 잘못되었습니다");
        return new(id, name, new DateTimeOffset(ticks, TimeSpan.Zero));
    }

    private static void WriteText(BinaryWriter writer, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        // 오류 메시지가 길어도 보내기에 실패하지 않게 자른다.
        if (bytes.Length > MaxTextBytes) bytes = Encoding.UTF8.GetBytes(text[..(MaxTextBytes / 4)]);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadText(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length is < 0 or > MaxTextBytes) throw new InvalidDataException($"글의 길이가 잘못되었습니다: {length}");
        return Encoding.UTF8.GetString(ReadBytes(reader, length));
    }

    private static byte[] ReadBytes(BinaryReader reader, int count)
    {
        byte[] bytes = reader.ReadBytes(count);
        return bytes.Length == count ? bytes : throw new EndOfStreamException();
    }

    private static Guid ReadGuid(BinaryReader reader) => new(ReadBytes(reader, 16));

    private static double ReadNumber(BinaryReader reader)
    {
        double value = reader.ReadDouble();
        return double.IsFinite(value) ? value : throw new InvalidDataException("숫자가 아닌 값이 들어 있습니다");
    }

    private static T ReadEnum<T>(byte value) where T : struct, Enum
    {
        var result = (T)Enum.ToObject(typeof(T), value);
        return Enum.IsDefined(result) ? result : throw new InvalidDataException($"{typeof(T).Name} 값이 잘못되었습니다: {value}");
    }
}
