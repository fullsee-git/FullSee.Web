using CommunityToolkit.Mvvm.ComponentModel;
using FullSee.Web.Controls;
using FullSee.Web.Network;

namespace FullSee.Master.ViewModels;

/// <summary>Inspector 한 대의 상태 칸.</summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    public InspectorViewModel(InspectorInfo info)
    {
        Info = info;
        Update(info);
    }

    [ObservableProperty] public partial InspectorInfo Info { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string StateText { get; private set; } = "";
    [ObservableProperty] public partial Condition Condition { get; private set; }
    /// <summary>알려야 할 문제. 없으면 비어 있다.</summary>
    [ObservableProperty] public partial string Problem { get; private set; } = "";

    public void Update(InspectorInfo info)
    {
        Info = info;
        Title = info.Name.Length == 0 ? L.T($"Inspector {info.Id}") : $"{info.Id}  {info.Name}";
        (StateText, Condition) = info switch
        {
            { IsConnected: false, Name: "" } => (L.T("연결 대기"), Condition.None),
            { IsConnected: false } => (L.T("연결 끊김"), Condition.Bad),
            { Status.State: InspectorState.Faulted } => (L.T("검사 오류"), Condition.Bad),
            { Status.State: InspectorState.Running } => (L.T("검사 중"), Condition.Good),
            _ => (L.T("정지"), Condition.None),
        };
        Problem = info.Status.Lost > 0 ? L.T($"보관 한도를 넘어 결과 {info.Status.Lost}건을 잃었습니다") : L.External(info.Status.Problem);
    }
}
