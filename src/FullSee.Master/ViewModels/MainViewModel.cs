using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FullSee.Web.Controls;

namespace FullSee.Master.ViewModels;

/// <param name="Mm">null 이면 롤 전체.</param>
public sealed record ViewLength(string Name, double? Mm);

/// <summary>메인 화면. 결과가 올 때마다가 아니라 Refresh 를 부를 때만 화면을 바꾸므로 불량이 몰려도 통신이 밀리지 않는다.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxRecent = 200;
    private const double MinimumViewMm = 5000;
    private readonly MasterStation _station;
    private readonly List<MapDefect> _defects = [];
    private readonly List<MapMissed> _missed = [];

    public MainViewModel(MasterStation station)
    {
        _station = station;
        Inspectors = [.. station.Inspectors.Select(i => new InspectorViewModel(i))];
        SelectedViewLength = ViewLengths[0];
        LotName = NewLotName();
        Refresh();
    }

    public IReadOnlyList<InspectorViewModel> Inspectors { get; }
    public ObservableCollection<RollMap> Lots { get; } = [];
    /// <summary>최근 불량. 새것이 위에 온다.</summary>
    public ObservableCollection<MapDefect> Recent { get; } = [];
    public IReadOnlyList<ViewLength> ViewLengths { get; } =
        [new(L.T("전체"), null), new(L.T("최근 10 m"), 10_000), new(L.T("최근 50 m"), 50_000), new(L.T("최근 200 m"), 200_000)];
    public string AddressText => L.T($"{_station.Settings.Address}:{_station.Settings.Port} 에서 Inspector {_station.Settings.InspectorCount}대를 기다립니다");

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial string LotName { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))] public partial bool IsRunning { get; private set; }
    [ObservableProperty] public partial RollMap? SelectedLot { get; set; }
    [ObservableProperty] public partial ViewLength SelectedViewLength { get; set; }
    [ObservableProperty] public partial MapScene? Scene { get; private set; }
    [ObservableProperty] public partial MapDefect? Selected { get; set; }
    /// <summary>목록에서 고른 줄. 맵에서 고른 불량이 목록에 없으면 null 이다.</summary>
    [ObservableProperty] public partial MapDefect? SelectedRow { get; set; }
    [ObservableProperty] public partial int DefectCount { get; private set; }
    [ObservableProperty] public partial int DarkCount { get; private set; }
    [ObservableProperty] public partial int BrightCount { get; private set; }
    [ObservableProperty] public partial double LengthM { get; private set; }
    [ObservableProperty] public partial double MissedM { get; private set; }
    [ObservableProperty] public partial bool HasMissed { get; private set; }
    [ObservableProperty] public partial int ConnectedCount { get; private set; }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        RollMap map = _station.StartLot(LotName.Trim());
        IsRunning = true;
        Lots.Insert(0, map);
        SelectedLot = map;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        _station.StopLot();
        IsRunning = false;
        LotName = NewLotName();
    }

    private bool CanStart() => !IsRunning && !string.IsNullOrWhiteSpace(LotName);

    /// <summary>화면 스레드에서 주기적으로 부른다.</summary>
    public void Refresh()
    {
        var inspectors = _station.Inspectors;
        foreach (var (inspector, info) in Inspectors.Zip(inspectors)) inspector.Update(info);
        ConnectedCount = inspectors.Count(i => i.IsConnected);
        SyncLots();
        if (SelectedLot is not { } map)
        {
            Scene = null;
            return;
        }

        int before = _defects.Count;
        map.ReadNew(_defects, _missed);
        for (int i = Math.Max(before, _defects.Count - MaxRecent); i < _defects.Count; i++) Recent.Insert(0, _defects[i]);
        while (Recent.Count > MaxRecent) Recent.RemoveAt(Recent.Count - 1);
        for (int i = before; i < _defects.Count; i++)
        {
            if (_defects[i].Defect.Kind == DefectKind.Dark) DarkCount++;
            else BrightCount++;
        }
        DefectCount = _defects.Count;

        // 결과를 다 받았으면 확정된 길이를, 아니면 상태로 온 위치를 쓴다.
        MapLane[] lanes = [.. inspectors.Where(i => i.WidthMm > 0).Select(i => new MapLane(i.Id, i.OffsetMm, i.WidthMm,
            map.LengthOf(i.Id) ?? (i.Status.LotId == map.Lot.Id ? i.Status.PositionMm : LastKnown(i.Id))))];
        double length = lanes.Length == 0 ? 0 : lanes.Max(l => l.LengthMm);
        double missed = _missed.Sum(m => m.Range.EndMm - m.Range.StartMm);
        (LengthM, MissedM, HasMissed) = (length / 1000, missed / 1000, missed > 0);

        double view = SelectedViewLength.Mm ?? Math.Max(length, MinimumViewMm), end = Math.Max(length, view);
        Scene = new(_defects, _missed, lanes, _station.Settings.WebWidthMm, end - view, end);
    }

    private double LastKnown(int inspectorId) => Math.Max(
        _defects.Where(d => d.InspectorId == inspectorId).Select(d => d.Defect.YMm).DefaultIfEmpty().Max(),
        _missed.Where(m => m.InspectorId == inspectorId).Select(m => m.Range.EndMm).DefaultIfEmpty().Max());

    /// <summary>다시 켠 Master 가 이전 Lot 을 받았거나 오래된 Lot 을 버렸으면 목록을 맞춘다.</summary>
    private void SyncLots()
    {
        IReadOnlyList<RollMap> lots = _station.Lots;
        foreach (RollMap map in lots.Where(m => !Lots.Contains(m))) Lots.Insert(0, map);
        foreach (RollMap old in Lots.Where(m => !lots.Contains(m)).ToList()) Lots.Remove(old);
        SelectedLot ??= Lots.FirstOrDefault();
    }

    partial void OnSelectedLotChanged(RollMap? value)
    {
        _defects.Clear();
        _missed.Clear();
        Recent.Clear();
        (DarkCount, BrightCount, Selected) = (0, 0, null);
        Refresh();
    }

    partial void OnSelectedViewLengthChanged(ViewLength value)
    {
        if (Inspectors is not null) Refresh();
    }

    partial void OnSelectedChanged(MapDefect? value) => SelectedRow = value is not null && Recent.Contains(value) ? value : null;

    partial void OnSelectedRowChanged(MapDefect? value)
    {
        if (value is not null) Selected = value;
    }

    private static string NewLotName() => $"LOT-{DateTime.Now:yyyyMMdd-HHmmss}";
}
