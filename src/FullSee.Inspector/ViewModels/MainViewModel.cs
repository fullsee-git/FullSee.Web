using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FullSee.Web.Controls;

namespace FullSee.Inspector.ViewModels;

/// <summary>Inspector 의 화면. 시작과 정지는 Master 가 정하므로 보기만 한다. Refresh 를 부를 때만 바뀐다.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxRecent = 24;
    private readonly InspectorStation _station;

    public MainViewModel(InspectorStation station)
    {
        _station = station;
        CameraSettings camera = station.Settings.Camera;
        double width = camera.WidthPixels * camera.PixelMm, offset = station.Inspector.OffsetMm;
        Title = L.T($"{station.Inspector.Id}번 {station.Inspector.Name}");
        CameraText = L.T($"가상 카메라 {camera.WidthPixels:N0} px, {camera.PixelMm:0.###} mm/px, 폭 {offset:N1} ~ {offset + width:N1} mm");
        Refresh();
    }

    public string Title { get; }
    public string CameraText { get; }
    /// <summary>최근 불량. 새것이 앞에 온다.</summary>
    public ObservableCollection<Defect> Recent { get; } = [];

    [ObservableProperty] public partial InspectorStatus Status { get; private set; } = InspectorStatus.Empty;
    [ObservableProperty] public partial string LotName { get; private set; } = "-";
    [ObservableProperty] public partial string StateText { get; private set; } = "";
    [ObservableProperty] public partial Condition Condition { get; private set; }
    [ObservableProperty] public partial string ConnectionText { get; private set; } = "";
    [ObservableProperty] public partial Condition ConnectionCondition { get; private set; }
    [ObservableProperty] public partial string Problem { get; private set; } = "";
    [ObservableProperty] public partial long DefectCount { get; private set; }
    [ObservableProperty] public partial WebPreview? Preview { get; private set; }

    /// <summary>화면 스레드에서 주기적으로 부른다.</summary>
    public void Refresh()
    {
        Status = _station.GetStatus();
        LotName = _station.Lot?.Name ?? "-";
        DefectCount = _station.DefectCount;
        (StateText, Condition) = Status.State switch
        {
            InspectorState.Running => (L.T("검사 중"), Condition.Good),
            InspectorState.Faulted => (L.T("검사 오류"), Condition.Bad),
            _ => (L.T("정지"), Condition.None),
        };
        (ConnectionText, ConnectionCondition) = _station.IsConnected ? (L.T("Master 연결됨"), Condition.Good) : (L.T("Master 연결 안 됨"), Condition.Warning);
        Problem = Status.Problem.Length > 0 ? L.External(Status.Problem)
            : Status.Lost > 0 ? L.T($"보관 한도를 넘어 결과 {Status.Lost}건을 잃었습니다")
            : _station.IsConnected ? "" : L.External(_station.ConnectionProblem);
        if (_station.TakePreview() is { } preview) Preview = preview;
        while (_station.TryTakeRecent(out Defect? defect)) Recent.Insert(0, defect!);
        while (Recent.Count > MaxRecent) Recent.RemoveAt(Recent.Count - 1);
    }
}
