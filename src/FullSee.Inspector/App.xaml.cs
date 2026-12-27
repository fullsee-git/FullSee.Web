using System.IO;
using System.Windows;
using FullSee.Controls;
using FullSee.Inspector.ViewModels;

namespace FullSee.Inspector;

/// <summary>실행: FullSee.Inspector.exe [--id 번호]. 번호가 없으면 설정 파일의 첫 번째. 한 PC 에서 번호마다 하나씩 켤 수 있다.</summary>
public partial class App : Application
{
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            InspectorsSettings settings = SettingsFile.Load<InspectorsSettings>(Path.Combine(AppContext.BaseDirectory, "config", "inspectors.json")).Checked();
            InspectorSettings inspector = Choose(settings, e.Args);
            _instance = SingleInstance.TryStart($"FullSee.Web.Inspector.{inspector.Id}", () => Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is { } window) SingleInstance.BringToFront(window);
            }));
            if (_instance is null)
            {
                Shutdown();
                return;
            }
            var station = new InspectorStation(settings, inspector, lot => NativeEngine.ForVirtualWeb(settings, inspector, lot));
            station.Open();
            new MainWindow(station, new MainViewModel(station)).Show();
        }
        catch (Exception ex)
        {
            // 메시지창이 마지막 창이면 닫힐 때 종료 코드 0 으로 먼저 끝나므로 막는다.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            MessageWindow.Show(null, new(L.T("FullSee Inspector 시작 실패"), ex.Message, MessageKind.Error));
            Shutdown(1);
        }
    }

    private static InspectorSettings Choose(InspectorsSettings settings, string[] args) => args switch
    {
        [] => settings.Inspectors[0],
        ["--id", var text] when int.TryParse(text, out int id) => settings.Find(id),
        _ => throw new ArgumentException(L.T($"실행 옵션을 알 수 없습니다: {string.Join(' ', args)}")),
    };

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        _instance?.Dispose();
    }
}
