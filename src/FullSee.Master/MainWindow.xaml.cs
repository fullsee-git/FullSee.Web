using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using FullSee.Controls;
using FullSee.Master.ViewModels;

namespace FullSee.Master;

public partial class MainWindow : Window
{
    private readonly MasterStation _station;
    private readonly DispatcherTimer _timer;
    private bool _isAsking, _isDisposed;

    public MainWindow(MasterStation station, MainViewModel viewModel)
    {
        InitializeComponent();
        _station = station;
        DataContext = viewModel;
        _timer = new(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => viewModel.Refresh(), Dispatcher);
    }

    /// <summary>시험처럼 묻지 않고 닫아야 할 때 false 로 바꾼다.</summary>
    public bool AsksBeforeClosing { get; set; } = true;

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isDisposed) return;
        e.Cancel = true;
        if (_isAsking) return;
        _isAsking = true;
        // 닫기 처리가 취소로 끝난 뒤에 메시지창을 띄운다.
        await Dispatcher.Yield();
        if (AsksBeforeClosing && _station.Running is { } lot && !MessageWindow.Show(this, new(L.T("종료"),
            L.T($"Lot '{lot.Name}' 을 검사하고 있습니다. 종료하면 모아 둔 불량 맵이 사라집니다. 종료할까요?"), MessageKind.Question)))
        {
            _isAsking = false;
            return;
        }
        IsEnabled = false;
        _timer.Stop();
        await _station.DisposeAsync();
        _isDisposed = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
}
