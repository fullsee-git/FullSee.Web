namespace FullSee.Web;

public sealed record MapDefect(int InspectorId, Defect Defect);
public sealed record MapMissed(int InspectorId, MissedRange Range);

/// <summary>Lot 하나의 불량 맵. 통신 스레드가 더하고 화면이 늘어난 만큼만 읽어 간다.</summary>
public sealed class RollMap(LotInfo lot)
{
    private readonly Lock _sync = new();
    private readonly List<MapDefect> _defects = [];
    private readonly List<MapMissed> _missed = [];
    private readonly Dictionary<int, double> _lengths = [];

    public LotInfo Lot { get; } = lot;

    public void Add(int inspectorId, ResultItem item)
    {
        lock (_sync)
        {
            switch (item)
            {
                case Defect defect: _defects.Add(new(inspectorId, defect)); break;
                case MissedRange range: _missed.Add(new(inspectorId, range)); break;
                case LotEnd end: _lengths[inspectorId] = end.LengthMm; break;
            }
        }
    }

    /// <summary>이미 읽은 뒤에 더해진 것만 붙인다.</summary>
    public void ReadNew(List<MapDefect> defects, List<MapMissed> missed)
    {
        lock (_sync)
        {
            if (_defects.Count > defects.Count) defects.AddRange(_defects[defects.Count..]);
            if (_missed.Count > missed.Count) missed.AddRange(_missed[missed.Count..]);
        }
    }

    /// <summary>결과를 끝까지 보낸 Inspector 의 검사 길이. 아직이면 null.</summary>
    public double? LengthOf(int inspectorId)
    {
        lock (_sync) return _lengths.TryGetValue(inspectorId, out double length) ? length : null;
    }
}
