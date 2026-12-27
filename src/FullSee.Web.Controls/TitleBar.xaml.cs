using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FullSee.Web.Controls;

/// <summary>FullSee 와 같은 모양의 제목 표시줄. 창은 WindowChrome 을 쓰고, 버튼의 명령은 여기서 창에 연결한다.</summary>
public partial class TitleBar : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(TitleBar), new("" ));
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(string), typeof(TitleBar), new(""));
    private bool _isAttached;

    public TitleBar()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }

    private void Attach()
    {
        if (_isAttached || Window.GetWindow(this) is not { } window) return;
        _isAttached = true;
        void Bind(ICommand command, Action action) => window.CommandBindings.Add(new(command, (_, _) => action()));
        Bind(SystemCommands.MinimizeWindowCommand, () => window.WindowState = WindowState.Minimized);
        Bind(SystemCommands.MaximizeWindowCommand, () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        Bind(SystemCommands.CloseWindowCommand, window.Close);
        CommandManager.InvalidateRequerySuggested();
    }
}
