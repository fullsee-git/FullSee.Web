namespace FullSee.Web;

/// <summary>값은 C++ 의 fullsee::web::DefectKind 와 같아야 한다.</summary>
public enum DefectKind { Dark = 0, Bright = 1 }

/// <summary>값은 C++ 의 fullsee::web::MissedReason 과 같아야 한다.</summary>
public enum MissedReason
{
    /// <summary>검사가 밀렸거나 촬상을 늦게 시작해 찍지 못했다.</summary>
    NotGrabbed = 0,
    /// <summary>불량이 너무 많아 다 구하지 못했다. 소재가 없거나 조명이 꺼졌을 수 있다.</summary>
    TooManyDefects = 1,
    InspectionError = 2,
}

/// <summary>Inspector 가 Master 로 보내는 결과. 하나도 빠지지 않게 번호를 매겨 보낸다.</summary>
public abstract record ResultItem;

/// <summary>불량 하나. X 는 롤의 왼쪽 끝, Y 는 Lot 의 시작점에서 잰 중심 위치이다.</summary>
/// <param name="Image">ImageSize x ImageSize 흑백 영상. 통신이 오래 끊겨 뺐으면 null.</param>
public sealed record Defect(DefectKind Kind, double XMm, double YMm, double WidthMm, double LengthMm, double AreaMm2, int Contrast, byte[]? Image) : ResultItem
{
    /// <summary>C++ 의 DefectImageSize 와 같아야 한다.</summary>
    public const int ImageSize = 64;
}

/// <summary>검사하지 못한 구간. 양품으로 보이지 않게 반드시 표시한다.</summary>
public sealed record MissedRange(double StartMm, double EndMm, MissedReason Reason) : ResultItem;

/// <summary>이 Inspector 가 Lot 의 결과를 모두 보냈다.</summary>
public sealed record LotEnd(double LengthMm) : ResultItem;

/// <param name="StartsAt">롤의 0 위치가 카메라를 지나는 시각. 가상 엔코더가 이 시각을 기준으로 위치를 맞춘다.</param>
public sealed record LotInfo(Guid Id, string Name, DateTimeOffset StartsAt);

public enum InspectorState { Idle, Running, Faulted }

/// <summary>화면에 보일 현재 상태. 놓쳐도 다음 것이 오므로 번호를 매기지 않는다.</summary>
/// <param name="LotId">위치와 검사하지 못한 길이가 속한 Lot.</param>
/// <param name="Unsent">Master 가 아직 받았다고 하지 않은 결과 수.</param>
/// <param name="Lost">보관 한도를 넘어 버린 결과 수. 0 이 아니면 불량 맵이 완전하지 않다.</param>
public sealed record InspectorStatus(InspectorState State, Guid LotId, double PositionMm, double SpeedMPerMin, double MissedMm, int WaitingFrames,
    double InspectMs, int Unsent, long Lost, string Problem)
{
    public static readonly InspectorStatus Empty = new(InspectorState.Idle, Guid.Empty, 0, 0, 0, 0, 0, 0, 0, "");
}
