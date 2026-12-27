using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FullSee.Web;

/// <summary>config/master.json</summary>
public sealed record MasterSettings
{
    public const int MaxInspectors = 8;

    /// <summary>Inspector 를 기다리는 주소. 127.0.0.1 이면 이 PC 의 Inspector 만 연결할 수 있다.</summary>
    public string Address { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 47800;
    public int InspectorCount { get; init; } = 2;
    public double WebWidthMm { get; init; } = 820;

    public MasterSettings Checked()
    {
        if (!IPAddress.TryParse(Address, out _)) throw new InvalidDataException($"address '{Address}' 는 IP 주소가 아닙니다");
        SettingsFile.CheckPort(Port);
        if (InspectorCount is < 1 or > MaxInspectors) throw new InvalidDataException($"inspectorCount 는 1~{MaxInspectors} 이어야 합니다");
        if (!(WebWidthMm > 0)) throw new InvalidDataException("webWidthMm 는 0 보다 커야 합니다");
        return this;
    }
}

/// <summary>config/inspectors.json. 모든 PC 에 같은 파일을 두고, 실행할 때 --id 로 자기 번호를 고른다.</summary>
public sealed record InspectorsSettings
{
    public string MasterHost { get; init; } = "127.0.0.1";
    public int MasterPort { get; init; } = 47800;
    public CameraSettings Camera { get; init; } = new();
    public DetectionSettings Detection { get; init; } = new();
    public VirtualWebSettings VirtualWeb { get; init; } = new();
    public IReadOnlyList<InspectorSettings> Inspectors { get; init; } = [];

    public InspectorsSettings Checked()
    {
        if (string.IsNullOrWhiteSpace(MasterHost)) throw new InvalidDataException("masterHost 가 비어 있습니다");
        SettingsFile.CheckPort(MasterPort);
        if (Camera.WidthPixels is < 512 or > 65536) throw new InvalidDataException("camera.widthPixels 는 512~65536 이어야 합니다");
        if (Camera.LinesPerFrame is < 64 or > 16384) throw new InvalidDataException("camera.linesPerFrame 은 64~16384 이어야 합니다");
        if (!(Camera.PixelMm > 0) || !(Camera.LineMm > 0)) throw new InvalidDataException("camera.pixelMm 과 lineMm 은 0 보다 커야 합니다");
        if (!(VirtualWeb.SpeedMPerMin > 0)) throw new InvalidDataException("virtualWeb.speedMPerMin 은 0 보다 커야 합니다");
        if (Inspectors.Count is < 1 or > MasterSettings.MaxInspectors) throw new InvalidDataException($"inspectors 는 1~{MasterSettings.MaxInspectors}대 이어야 합니다");
        if (Inspectors.Any(i => i.Id is < 1 or > MasterSettings.MaxInspectors)) throw new InvalidDataException($"inspectors 의 id 는 1~{MasterSettings.MaxInspectors} 이어야 합니다");
        if (Inspectors.DistinctBy(i => i.Id).Count() != Inspectors.Count) throw new InvalidDataException("inspectors 의 id 가 겹칩니다");
        return this;
    }

    public InspectorSettings Find(int id) =>
        Inspectors.FirstOrDefault(i => i.Id == id) ?? throw new InvalidDataException($"inspectors 에 id {id} 가 없습니다");
}

/// <param name="Id">1~8. 겹치면 Master 가 나중에 연결한 쪽을 받지 않는다.</param>
/// <param name="OffsetMm">롤의 왼쪽 끝에서 카메라의 첫 픽셀까지의 거리.</param>
public sealed record InspectorSettings(int Id, string Name, double OffsetMm);

public sealed record CameraSettings
{
    public int WidthPixels { get; init; } = 8192;
    public int LinesPerFrame { get; init; } = 1024;
    public int BufferCount { get; init; } = 16;
    public int WorkerCount { get; init; } = 2;
    /// <summary>폭 방향 픽셀 하나의 크기.</summary>
    public double PixelMm { get; init; } = 0.05;
    /// <summary>길이 방향 한 줄의 간격. 엔코더 펄스로 정해진다.</summary>
    public double LineMm { get; init; } = 0.05;
}

public sealed record DetectionSettings
{
    public int DarkThreshold { get; init; } = 30;
    public int BrightThreshold { get; init; } = 30;
    public int MinAreaPixels { get; init; } = 9;
    public int MaxDefectsPerFrame { get; init; } = 200;
}

/// <summary>가상 카메라가 흉내 내는 롤.</summary>
public sealed record VirtualWebSettings
{
    public double SpeedMPerMin { get; init; } = 60;
    public double DefectRate { get; init; } = 0.3;
}

public static class SettingsFile
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static T Load<T>(string path)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("내용이 비어 있습니다"); }
        catch (JsonException e) { throw new InvalidDataException($"{path} 를 읽지 못했습니다: {e.Message}", e); }
    }

    internal static void CheckPort(int port)
    {
        if (port is < 1 or > 65535) throw new InvalidDataException($"포트 {port} 는 1~65535 이어야 합니다");
    }
}
