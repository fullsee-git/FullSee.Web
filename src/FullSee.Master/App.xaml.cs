using System.IO;
using System.Windows;
using FullSee.Controls;
using FullSee.Master.ViewModels;

namespace FullSee.Master;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _instance = SingleInstance.TryStart("FullSee.Web.Master", () => Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is { } window) SingleInstance.BringToFront(window);
            }));
            if (_instance is null)
            {
                Shutdown();
                return;
            }
            MasterSettings settings = SettingsFile.Load<MasterSettings>(Path.Combine(AppContext.BaseDirectory, "config", "master.json")).Checked();
            var station = new MasterStation(settings);
            station.Open();
            new MainWindow(station, new MainViewModel(station)).Show();
        }
        catch (Exception ex)
        {
            // 메시지창이 마지막 창이면 닫힐 때 종료 코드 0 으로 먼저 끝나므로 막는다.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            MessageWindow.Show(null, new(L.T("FullSee Master 시작 실패"), ex.Message, MessageKind.Error));
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        _instance?.Dispose();
    }
}
